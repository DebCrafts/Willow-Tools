using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Interop;
using WillowTools.Core.Native;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Shared desktop visibility manager for all non-topmost widget windows.
/// Uses a single ticker instead of per-widget polling to reduce overhead.
/// </summary>
public sealed class DesktopVisibilityManager : IDisposable
{
    private readonly DispatcherTicker _ticker;
    private readonly ConcurrentDictionary<IntPtr, WeakReference<WidgetWindow>> _windows = new();
    private bool _disposed;

    public DesktopVisibilityManager()
    {
        // Check at 1 second interval (slower than per-widget 400ms)
        _ticker = new DispatcherTicker(TickAll, TimeSpan.FromSeconds(1));
        _ticker.Start();
    }

    public void Register(WidgetWindow window)
    {
        if (window == null)
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            _windows[handle] = new WeakReference<WidgetWindow>(window);
        }
    }

    public void Unregister(WidgetWindow window)
    {
        if (window == null)
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            _windows.TryRemove(handle, out _);
        }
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
        _ticker.Dispose();
        _windows.Clear();
    }
}