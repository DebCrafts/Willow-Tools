using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Borderless, draggable host window for a single widget.
/// </summary>
public partial class WidgetWindow : Window
{
    private readonly WidgetInfo _widget;
    private readonly Action<WidgetInfo, double, double> _onMoved;
    private readonly Action<WidgetInfo> _onClose;
    private readonly bool _baseTopmost;
    private DispatcherTimer? _desktopTimer;
    private bool _forcedTopmost;
    private bool _isClosed;

    public WidgetWindow(
        WidgetInfo widget,
        FrameworkElement content,
        Action<WidgetInfo, double, double> onMoved,
        Action<WidgetInfo> onClose)
    {
        InitializeComponent();

        _widget = widget;
        _onMoved = onMoved;
        _onClose = onClose;
        _baseTopmost = widget.Layer >= 2;
        ContentHost.Content = content;

        Title = widget.Name;
        Width = widget.Width <= 0 ? 300 : widget.Width;
        Height = widget.Height <= 0 ? 180 : widget.Height;
        Opacity = Math.Clamp(widget.Opacity <= 0 ? 1 : widget.Opacity, 0.15, 1);
        Topmost = _baseTopmost;
        Left = widget.X;
        Top = widget.Y;

        var menu = new ContextMenu();
        var closeItem = new MenuItem { Header = "Close widget" };
        closeItem.Click += (_, _) => Close();
        var lockItem = new MenuItem { Header = "Click-through", IsCheckable = true, IsChecked = widget.ClickThrough };
        lockItem.Click += (_, _) => SetClickThrough(lockItem.IsChecked);
        menu.Items.Add(lockItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(closeItem);
        RootBorder.ContextMenu = menu;

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        SourceInitialized += (_, _) =>
        {
            if (widget.ClickThrough)
            {
                SetClickThrough(true);
            }

            if (!_baseTopmost)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                timer.Tick += (_, _) => KeepVisibleOnDesktop();
                timer.Start();
                _desktopTimer = timer;
            }
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _desktopTimer?.Stop();
            _onClose(_widget);
            (ContentHost.Content as IDisposable)?.Dispose();
        };
    }

    /// <summary>
    /// Windows 11 hides normal windows when the desktop is shown (Win+D).
    /// Desktop widgets should behave like Rainmeter skins: stay on the desktop
    /// while it is in front, then fall behind regular windows again.
    /// </summary>
    private void KeepVisibleOnDesktop()
    {
        if (_isClosed)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var foreground = NativeMethods.GetForegroundWindow();
        var ownProcess = foreground != IntPtr.Zero &&
            NativeMethods.GetWindowThreadProcessId(foreground, out var owner) != 0 &&
            owner == (uint)Environment.ProcessId;

        if (NativeMethods.IsDesktopWindow(foreground) || ownProcess)
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            if (!Topmost)
            {
                Topmost = true;
                _forcedTopmost = true;
            }

            NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOWNOACTIVATE);
        }
        else if (_forcedTopmost)
        {
            _forcedTopmost = false;
            Topmost = false;
            NativeMethods.SetWindowPos(
                handle,
                NativeMethods.HWND_BOTTOM,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
                _onMoved(_widget, Left, Top);
            }
            catch (InvalidOperationException)
            {
                // DragMove can fail if the mouse button was released quickly.
            }
        }
    }

    private void SetClickThrough(bool enabled)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        if (enabled)
        {
            style |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            style &= ~NativeMethods.WS_EX_TRANSPARENT;
            style &= ~NativeMethods.WS_EX_NOACTIVATE;
        }

        NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, style);
    }
}
