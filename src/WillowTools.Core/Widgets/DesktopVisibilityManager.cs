using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WillowTools.Core.Native;

namespace WillowTools.Core.Widgets;

/// <summary>
/// A non-topmost overlay window whose visibility follows the desktop.
/// Implemented by both built-in/plugin widget hosts and Rainmeter skin hosts.
/// </summary>
public interface IDesktopVisibilityTarget
{
    bool IsClosed { get; }

    void UpdateDesktopVisibility(IntPtr foreground, bool isDesktop, bool ownProcess);
}

/// <summary>
/// Shared desktop visibility manager for all non-topmost widget windows.
/// Reacts to foreground and minimize events so widgets drop behind other apps
/// instantly, with a single slow ticker as a fallback for shell edge cases
/// such as Show Desktop or Explorer restarts that may not raise a foreground
/// event.
/// </summary>
public sealed class DesktopVisibilityManager : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTicker _ticker;
    private readonly NativeMethods.WinEventDelegate _foregroundProc;
    private readonly ConcurrentDictionary<IntPtr, WeakReference<IDesktopVisibilityTarget>> _windows = new();
    private IntPtr _foregroundHook;
    private IntPtr _minimizeHook;
    private int _tickQueued;
    private volatile bool _disposed;

    public DesktopVisibilityManager()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _foregroundProc = OnWindowEvent;

        // Fallback only; foreground changes are handled immediately by the hooks.
        _ticker = new DispatcherTicker(TickAll, TimeSpan.FromSeconds(1));
        _ticker.Start();

        try
        {
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _foregroundProc,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);
        }
        catch
        {
            // The fallback ticker still keeps visibility in sync.
        }

        try
        {
            _minimizeHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
                NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero,
                _foregroundProc,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);
        }
        catch
        {
            // Minimize events are optional; foreground changes still work.
        }
    }

    public void Register(IDesktopVisibilityTarget window)
    {
        if (window == null)
        {
            return;
        }

        var handle = new WindowInteropHelper((Window)window).Handle;
        if (handle != IntPtr.Zero)
        {
            _windows[handle] = new WeakReference<IDesktopVisibilityTarget>(window);
            EvaluateNow();
        }
    }

    public void Unregister(IDesktopVisibilityTarget window)
    {
        if (window == null)
        {
            return;
        }

        var handle = new WindowInteropHelper((Window)window).Handle;
        if (handle != IntPtr.Zero)
        {
            _windows.TryRemove(handle, out _);
        }
    }

    private void OnWindowEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed)
        {
            return;
        }

        EvaluateNow();
    }

    private void EvaluateNow()
    {
        if (_disposed || _windows.IsEmpty)
        {
            return;
        }

        if (Interlocked.Exchange(ref _tickQueued, 1) != 0)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            Interlocked.Exchange(ref _tickQueued, 0);
            if (!_disposed)
            {
                TickAll();
            }
        }));
    }

    private Task TickAll()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        var foreground = NativeMethods.GetForegroundWindow();
        var ownProcess = foreground != IntPtr.Zero &&
            NativeMethods.GetWindowThreadProcessId(foreground, out var owner) != 0 &&
            owner == (uint)Environment.ProcessId;
        var isDesktop = NativeMethods.IsDesktopWindow(foreground);

        // Collect dead references to clean up
        var deadKeys = new List<IntPtr>();

        foreach (var (handle, weakRef) in _windows)
        {
            if (!weakRef.TryGetTarget(out var window) || window.IsClosed)
            {
                deadKeys.Add(handle);
                continue;
            }

            window.UpdateDesktopVisibility(foreground, isDesktop, ownProcess);
        }

        foreach (var key in deadKeys)
        {
            _windows.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }

        if (_minimizeHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_minimizeHook);
            _minimizeHook = IntPtr.Zero;
        }

        _ticker.Dispose();
        _windows.Clear();
        GC.SuppressFinalize(this);
    }
}
