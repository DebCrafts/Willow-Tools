using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Borderless, draggable host window for a single widget.
/// </summary>
public partial class WidgetWindow : Window, IDesktopVisibilityTarget
{
    private readonly WidgetInfo _widget;
    private readonly Action<WidgetInfo, double, double> _onMoved;
    private readonly Action<WidgetInfo, bool> _onLockChanged;
    private readonly Action<WidgetInfo> _onClose;
    private readonly bool _baseTopmost;
    private readonly DesktopVisibilityManager? _visibilityManager;
    private bool? _desktopShown;
    private bool _isClosed;
    private bool _locked;

    public WidgetWindow(
        WidgetInfo widget,
        FrameworkElement content,
        Action<WidgetInfo, double, double> onMoved,
        Action<WidgetInfo, bool> onLockChanged,
        Action<WidgetInfo> onClose,
        DesktopVisibilityManager? visibilityManager = null,
        bool frameless = false)
    {
        InitializeComponent();

        if (frameless)
        {
            // Rainmeter skin windows are transparent: the skin itself paints
            // everything that should be visible, so no host card, border,
            // padding or shadow is drawn around the view.
            RootBorder.CornerRadius = new CornerRadius(0);
            RootBorder.Background = System.Windows.Media.Brushes.Transparent;
            RootBorder.BorderBrush = null;
            RootBorder.BorderThickness = new Thickness(0);
            RootBorder.Padding = new Thickness(0);
            RootBorder.Effect = null;
            ContentHost.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
            ContentHost.VerticalContentAlignment = System.Windows.VerticalAlignment.Top;
        }

        _widget = widget;
        _onMoved = onMoved;
        _onLockChanged = onLockChanged;
        _onClose = onClose;
        _locked = widget.Locked;
        _baseTopmost = widget.Layer >= 2;
        _visibilityManager = visibilityManager;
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

        var lockPositionItem = new MenuItem
        {
            Header = "Lock position",
            IsCheckable = true,
            IsChecked = _locked
        };
        lockPositionItem.Click += (_, _) => SetLocked(lockPositionItem.IsChecked);

        var clickThroughItem = new MenuItem
        {
            Header = "Click-through",
            IsCheckable = true,
            IsChecked = widget.ClickThrough
        };
        clickThroughItem.Click += (_, _) => SetClickThrough(clickThroughItem.IsChecked);

        menu.Items.Add(lockPositionItem);
        menu.Items.Add(clickThroughItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(closeItem);
        RootBorder.ContextMenu = menu;

        SetLocked(_locked, notify: false);

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        SourceInitialized += (_, _) =>
        {
            if (widget.ClickThrough)
            {
                SetClickThrough(true);
            }

            if (!_baseTopmost)
            {
                _visibilityManager?.Register(this);
            }
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            if (!_baseTopmost)
            {
                _visibilityManager?.Unregister(this);
            }
            _onClose(_widget);
            (ContentHost.Content as IDisposable)?.Dispose();
        };
    }

    public bool IsClosed => _isClosed;

    /// <summary>
    /// Called by the shared DesktopVisibilityManager to update this window's
    /// visibility state based on the current foreground window.
    /// </summary>
    public void UpdateDesktopVisibility(IntPtr foreground, bool isDesktop, bool ownProcess)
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

        if (isDesktop || ownProcess)
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            if (_desktopShown != true)
            {
                _desktopShown = true;
                OverlayWindowHelper.ShowOverlay(handle);
            }
            else
            {
                // Keep the window visible and above the desktop when Win+D or
                // Explorer restarts rearrange the shell z-order.
                NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOWNOACTIVATE);
            }
        }
        else if (_desktopShown != false)
        {
            // Hide completely while another app is in front so the widget
            // behaves like desktop content and never floats above that app.
            _desktopShown = false;
            OverlayWindowHelper.HideOverlay(handle);
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_locked || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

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

    /// <summary>
    /// Locks or unlocks the widget position. Called from the context menu and
    /// from Core when a profile restores a locked layout.
    /// </summary>
    public void SetLocked(bool locked, bool notify = true)
    {
        _locked = locked;

        if (notify)
        {
            _onLockChanged(_widget, locked);
        }
    }

    private void SetClickThrough(bool enabled)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        OverlayWindowHelper.SetClickThrough(handle, enabled);
    }
}
