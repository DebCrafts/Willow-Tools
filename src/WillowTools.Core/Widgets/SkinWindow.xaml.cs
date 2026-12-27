using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WillowTools.Common.Services;
using WillowTools.Core.Native;
using WillowTools.Core.Widgets.Engine;
using MediaColor = System.Windows.Media.Color;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Callbacks from a widget window back into the host service.
/// </summary>
public sealed class SkinWindowCallbacks
{
    public Action<WidgetInfo, double, double>? Moved { get; init; }

    public Action<WidgetInfo, bool>? LockChanged { get; init; }

    public Action<WidgetInfo>? Closed { get; init; }

    public Action<WidgetInfo>? Refresh { get; init; }

    public Action? RefreshAll { get; init; }

    public Action<string, string>? ActivateConfig { get; init; }

    public Action<string, string>? DeactivateConfig { get; init; }

    public Action<string, string>? ToggleConfig { get; init; }

    public Action? OpenWidgetsManager { get; init; }
}

/// <summary>
/// Frameless host window for Rainmeter skins and (in content mode) the regular
/// Willow widget card. Skin windows implement the full Rainmeter surface:
/// layout, meters, mouse actions, dragging, z-order, fades, context menu and
/// the InputText overlay. Non-topmost windows participate in the shared
/// DesktopVisibilityManager so they disappear instantly when another app is in front.
/// </summary>
public partial class SkinWindow : Window, ISkinHost, IDesktopVisibilityTarget
{
    private readonly WidgetInfo _widget;
    private readonly SkinWindowCallbacks _callbacks;
    private readonly DesktopVisibilityManager? _visibilityManager;
    private readonly bool _skinMode;
    private readonly SkinSurface? _surface;

    private SkinRuntime? _runtime;
    private DispatcherTimer? _updateTimer;
    private DispatcherTimer? _fadeTimer;
    private DispatcherTimer? _hoverTimer;
    private TextBox? _inputBox;
    private SkinMeasure? _inputMeasure;
    private string _inputArgs = string.Empty;

    private bool _isClosed;
    private bool _locked;
    private bool _clickThrough;
    private bool _topmostActive;
    private int _zPosition;
    private bool? _desktopShown;
    private bool _skinShown = true;
    private bool _draggable = true;
    private bool _snapEdges = true;
    private bool _keepOnScreen = true;
    private bool _savePosition = true;
    private int _fadeDuration = 250;
    private double _widgetOpacity = 1;
    private double _alphaFactor = 1;
    private double _targetOpacity = 1;
    private double _currentOpacity = 1;
    private SkinHoverMode _hoverMode = SkinHoverMode.None;
    private bool _hoverPointerInside;
    private double _fadeFrom;
    private double _fadeTo;
    private DateTime _fadeStart;
    private double _fadeTotalMs;
    private Action? _fadeDone;
    private bool _fadeActive;
    private bool _activating;

    private double _fixedWidth = 100;
    private double _fixedHeight = 100;
    private double _appliedWidth;
    private double _appliedHeight;

    // Pointer state
    private Point _mouseDownPoint;
    private Point _lastMousePoint;
    private bool _mouseDown;
    private bool _pressCanDrag;
    private bool _dragStarted;
    private bool _suppressLeftUp;
    private bool _suppressContextMenuForPress;
    private bool? _appliedClickThrough;
    private SkinMeter? _hoverMeter;
    private bool _hoverActive;

    /// <summary>Creates a regular Willow widget window hosting arbitrary content.</summary>
    public SkinWindow(
        WidgetInfo widget,
        FrameworkElement content,
        SkinWindowCallbacks callbacks,
        DesktopVisibilityManager? visibilityManager = null,
        bool frameless = false)
    {
        InitializeComponent();
        _widget = widget;
        _callbacks = callbacks;
        _visibilityManager = visibilityManager;
        _skinMode = false;
        _locked = widget.Locked;
        _clickThrough = widget.ClickThrough;
        _widgetOpacity = Math.Clamp(widget.Opacity <= 0 ? 1 : widget.Opacity, 0.15, 1);
        _alphaFactor = 1;
        _targetOpacity = _widgetOpacity;
        _currentOpacity = _widgetOpacity;
        _topmostActive = widget.Layer >= 2;

        if (frameless)
        {
            RootBorder.CornerRadius = new CornerRadius(0);
            RootBorder.Background = System.Windows.Media.Brushes.Transparent;
            RootBorder.BorderBrush = null;
            RootBorder.BorderThickness = new Thickness(0);
            RootBorder.Padding = new Thickness(0);
            RootBorder.Effect = null;
            ContentHost.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
            ContentHost.VerticalContentAlignment = System.Windows.VerticalAlignment.Top;
        }

        ContentHost.Content = content;
        Title = widget.Name;
        Width = widget.Width <= 0 ? 300 : widget.Width;
        Height = widget.Height <= 0 ? 180 : widget.Height;
        Opacity = _targetOpacity;
        Topmost = _topmostActive;
        Left = widget.X;
        Top = widget.Y;

        RootBorder.ContextMenu = BuildLegacyMenu();
        RootBorder.MouseLeftButtonDown += OnNativeMouseLeftButtonDown;

        SourceInitialized += OnSourceInitialized;
        Closed += OnWindowClosed;
    }

    /// <summary>Creates an empty Rainmeter skin host; call AttachSkin before Show.</summary>
    public SkinWindow(
        WidgetInfo widget,
        SkinWindowCallbacks callbacks,
        DesktopVisibilityManager? visibilityManager = null)
    {
        InitializeComponent();
        _widget = widget;
        _callbacks = callbacks;
        _visibilityManager = visibilityManager;
        _skinMode = true;
        _locked = widget.Locked;
        _widgetOpacity = Math.Clamp(widget.Opacity <= 0 ? 1 : widget.Opacity, 0.15, 1);
        _targetOpacity = _widgetOpacity;
        _currentOpacity = _widgetOpacity;

        RootBorder.Visibility = Visibility.Collapsed;
        RootBorder.IsHitTestVisible = false;
        RootBorder.Effect = null;
        RootBorder.ContextMenu = null;
        SkinHostCanvas.Visibility = Visibility.Visible;

        _surface = new SkinSurface(this)
        {
            Width = 100,
            Height = 100
        };
        Canvas.SetLeft(_surface, 0);
        Canvas.SetTop(_surface, 0);
        SkinHostCanvas.Children.Add(_surface);

        SkinHostCanvas.MouseMove += OnSkinMouseMove;
        SkinHostCanvas.MouseLeave += OnSkinMouseLeave;
        SkinHostCanvas.MouseEnter += OnSkinMouseEnter;
        SkinHostCanvas.MouseLeftButtonDown += OnSkinLeftMouseDown;
        SkinHostCanvas.MouseLeftButtonUp += OnSkinLeftMouseUp;
        SkinHostCanvas.MouseRightButtonDown += OnSkinRightMouseDown;
        SkinHostCanvas.MouseRightButtonUp += OnSkinRightMouseUp;
        SkinHostCanvas.MouseDown += OnSkinAnyMouseDown;
        SkinHostCanvas.MouseUp += OnSkinAnyMouseUp;
        SkinHostCanvas.MouseWheel += OnSkinMouseWheel;

        Title = widget.Name;
        Width = widget.Width <= 0 ? 300 : widget.Width;
        Height = widget.Height <= 0 ? 180 : widget.Height;
        Opacity = _targetOpacity;
        Topmost = false;
        Left = widget.X;
        Top = widget.Y;

        SourceInitialized += OnSourceInitialized;
        Closed += OnWindowClosed;
    }

    public bool IsClosed => _isClosed;

    public SkinRuntime? Runtime => _runtime;

    /// <summary>
    /// Binds a parsed skin runtime to this window, activates it and starts the
    /// update timer. Must be called on the UI thread before Show().
    /// </summary>
    public void AttachSkin(SkinRuntime runtime)
    {
        if (!_skinMode)
        {
            throw new InvalidOperationException("This window was not created as a skin window.");
        }

        if (_runtime != null)
        {
            DetachRuntime(_runtime);
        }

        _runtime = runtime;
        _surface!.Runtime = runtime;
        runtime.StateChanged += OnRuntimeStateChanged;
        runtime.ImmediateUpdateRequested += OnRuntimeImmediateUpdate;
        runtime.InputRequested += OnRuntimeInputRequested;

        var options = runtime.Options;
        _alphaFactor = Math.Clamp(options.AlphaValue, 0, 255) / 255.0;
        _fadeDuration = Math.Max(0, options.FadeDuration);
        _draggable = options.Draggable;
        _snapEdges = options.SnapEdges;
        _keepOnScreen = options.KeepOnScreen;
        _savePosition = options.SavePosition;
        _clickThrough = options.ClickThrough;
        _topmostActive = options.ZPosition > 0;
        _zPosition = options.ZPosition;
        _skinShown = !options.StartHidden;
        _hoverMode = options.OnHover;
        _hoverPointerInside = false;
        _targetOpacity = _widgetOpacity * GetEffectiveAlphaFactor();

        CancelFade();
        ClearInputBox();
        ClearHoverState(fireLeave: false);

        _activating = true;
        try
        {
            runtime.Activate();
        }
        finally
        {
            _activating = false;
        }

        _fixedWidth = Math.Max(1, runtime.SurfaceWidth);
        _fixedHeight = Math.Max(1, runtime.SurfaceHeight);
        ApplyLayoutSize(force: true);
        ApplyOpacity(_targetOpacity);

        var handle = GetHandle();
        if (handle != IntPtr.Zero)
        {
            UpdateWindowClickThrough();

            if (_topmostActive)
            {
                Topmost = true;
                OverlayWindowHelper.SetTopmost(handle, true);
            }
            else
            {
                Topmost = false;
                if (_zPosition < 0)
                {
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

            ApplyVisibility();
        }

        StopUpdateTimer();
        StartUpdateTimer();
        StartHoverTimer();
    }

    private void DetachRuntime(SkinRuntime runtime)
    {
        runtime.StateChanged -= OnRuntimeStateChanged;
        runtime.ImmediateUpdateRequested -= OnRuntimeImmediateUpdate;
        runtime.InputRequested -= OnRuntimeInputRequested;
        try
        {
            runtime.Dispose();
        }
        catch
        {
            // A refresh supersedes the old runtime; make sure it cannot keep rendering.
        }
    }

    // ---- Layout / window state ----

    private void OnRuntimeStateChanged()
    {
        if (_isClosed || _runtime == null || _activating)
        {
            return;
        }

        ApplyLayoutSize(force: false);
        _surface?.InvalidateVisual();
    }

    private void OnRuntimeImmediateUpdate()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (!_isClosed && _runtime != null)
            {
                _runtime.UpdateTick();
            }
        }));
    }

    private void ApplyLayoutSize(bool force)
    {
        if (_runtime == null)
        {
            return;
        }

        double width;
        double height;
        if (_runtime.Options.DynamicWindowSize)
        {
            width = Math.Max(1, _runtime.SurfaceWidth);
            height = Math.Max(1, _runtime.SurfaceHeight);
        }
        else
        {
            width = Math.Max(1, _fixedWidth);
            height = Math.Max(1, _fixedHeight);
        }

        if (!force &&
            Math.Abs(width - _appliedWidth) < 0.01 &&
            Math.Abs(height - _appliedHeight) < 0.01)
        {
            return;
        }

        _appliedWidth = width;
        _appliedHeight = height;
        if (_surface != null)
        {
            _surface.Width = width;
            _surface.Height = height;
        }

        Width = width;
        Height = height;

        if (!force && _runtime.Options.DynamicWindowSize && !_activating && !_isClosed)
        {
            if (KeepOnScreenAndSnap(snap: false))
            {
                NotifyMoved();
            }
        }
    }

    private bool KeepOnScreenAndSnap(bool snap)
    {
        if (_isClosed)
        {
            return false;
        }

        var left = Left;
        var top = Top;
        var width = Width;
        var height = Height;
        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualWidth = SystemParameters.VirtualScreenWidth;
        var virtualHeight = SystemParameters.VirtualScreenHeight;

        if (_keepOnScreen)
        {
            if (width <= virtualWidth)
            {
                left = Math.Clamp(left, virtualLeft, virtualLeft + virtualWidth - width);
            }
            else
            {
                left = virtualLeft;
            }

            if (height <= virtualHeight)
            {
                top = Math.Clamp(top, virtualTop, virtualTop + virtualHeight - height);
            }
            else
            {
                top = virtualTop;
            }
        }

        if (snap && _snapEdges)
        {
            const double threshold = 12;
            var right = left + width;
            var bottom = top + height;
            if (Math.Abs(left - virtualLeft) <= threshold)
            {
                left = virtualLeft;
            }

            if (Math.Abs(right - (virtualLeft + virtualWidth)) <= threshold)
            {
                left = virtualLeft + virtualWidth - width;
            }

            if (Math.Abs(top - virtualTop) <= threshold)
            {
                top = virtualTop;
            }

            if (Math.Abs(bottom - (virtualTop + virtualHeight)) <= threshold)
            {
                top = virtualTop + virtualHeight - height;
            }
        }

        if (Math.Abs(left - Left) > 0.01 || Math.Abs(top - Top) > 0.01)
        {
            Left = left;
            Top = top;
            return true;
        }

        return false;
    }

    private void NotifyMoved()
    {
        if (_isClosed)
        {
            return;
        }

        if (_skinMode && !_savePosition)
        {
            return;
        }

        _callbacks.Moved?.Invoke(_widget, Left, Top);
    }

    private IntPtr GetHandle()
    {
        try
        {
            return new WindowInteropHelper(this).Handle;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = GetHandle();
        if (handle == IntPtr.Zero)
        {
            return;
        }

        UpdateWindowClickThrough();

        if (_skinMode)
        {
            if (_topmostActive)
            {
                Topmost = true;
            }

            ApplyVisibility();
            if (!_topmostActive && _runtime != null)
            {
                _desktopShown = null;
                _visibilityManager?.Register(this);
            }
        }
        else if (!_topmostActive)
        {
            _visibilityManager?.Register(this);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        StopUpdateTimer();
        StopHoverTimer();
        CancelFade();
        ClearInputBox();

        if (_runtime != null)
        {
            _runtime.StateChanged -= OnRuntimeStateChanged;
            _runtime.ImmediateUpdateRequested -= OnRuntimeImmediateUpdate;
            _runtime.InputRequested -= OnRuntimeInputRequested;
            try
            {
                _runtime.Unload();
            }
            catch
            {
                // Unload actions are best-effort while the window is closing.
            }

            _runtime.Dispose();
            _runtime = null;
        }

        _visibilityManager?.Unregister(this);
        (ContentHost.Content as IDisposable)?.Dispose();
        _callbacks.Closed?.Invoke(_widget);
    }

    /// <summary>
    /// Called by DesktopVisibilityManager to show or hide desktop widgets
    /// based on the current foreground window.
    /// </summary>
    public void UpdateDesktopVisibility(IntPtr foreground, bool isDesktop, bool ownProcess)
    {
        if (_isClosed)
        {
            return;
        }

        var handle = GetHandle();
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
                ApplyVisibility();
            }
            else if (!_skinMode)
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOWNOACTIVATE);
            }
            else if (!_fadeActive)
            {
                ApplyVisibility();
            }
        }
        else if (_desktopShown != false)
        {
            _desktopShown = false;
            ApplyVisibility();
        }
    }

    private void ApplyVisibility()
    {
        if (_isClosed)
        {
            return;
        }

        var handle = GetHandle();
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (_skinMode && _fadeActive && !_skinShown)
        {
            // Let a fade-out animation finish before hiding the HWND.
            return;
        }

        var shouldShow = _skinShown && (_topmostActive || _desktopShown != false);
        if (shouldShow)
        {
            if (_topmostActive)
            {
                Topmost = true;
                NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOWNOACTIVATE);
            }
            else
            {
                OverlayWindowHelper.ShowOverlay(handle);
            }
        }
        else if (_topmostActive)
        {
            NativeMethods.ShowWindow(handle, NativeMethods.SW_HIDE);
        }
        else
        {
            OverlayWindowHelper.HideOverlay(handle);
        }
    }

    private void StopUpdateTimer()
    {
        if (_updateTimer != null)
        {
            _updateTimer.Stop();
            _updateTimer = null;
        }
    }

    private void StartUpdateTimer(int? intervalOverride = null)
    {
        StopUpdateTimer();
        if (_runtime == null)
        {
            return;
        }

        var interval = intervalOverride ?? _runtime.Options.UpdateMilliseconds;
        if (interval < 0)
        {
            return;
        }

        _updateTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(16, interval))
        };
        _updateTimer.Tick += (_, _) =>
        {
            if (!_isClosed)
            {
                _runtime?.UpdateTick();
            }
        };
        _updateTimer.Start();
    }

    // ---- OnHover ----

    private double GetEffectiveAlphaFactor()
    {
        if (_alphaFactor <= 0 || _hoverMode == SkinHoverMode.None)
        {
            return _alphaFactor;
        }

        return _hoverMode switch
        {
            // Rainmeter semantics:
            //   1 Hide     - fade to transparent while hovered.
            //   2 Fade in  - fade from AlphaValue to fully opaque while hovered.
            //   3 Fade out - fade from fully opaque to AlphaValue while hovered.
            SkinHoverMode.Hide => _hoverPointerInside ? 0 : _alphaFactor,
            SkinHoverMode.FadeIn => _hoverPointerInside ? 1.0 : _alphaFactor,
            SkinHoverMode.FadeOut => _hoverPointerInside ? _alphaFactor : 1.0,
            _ => _alphaFactor
        };
    }

    private void StartHoverTimer()
    {
        StopHoverTimer();
        if (!_skinMode || _hoverMode == SkinHoverMode.None)
        {
            return;
        }

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _hoverTimer.Tick += (_, _) => PollHover();
        _hoverTimer.Start();
    }

    private void StopHoverTimer()
    {
        if (_hoverTimer != null)
        {
            _hoverTimer.Stop();
            _hoverTimer = null;
        }
    }

    private void PollHover()
    {
        if (_isClosed || _hoverMode == SkinHoverMode.None || _runtime == null || !IsVisible)
        {
            return;
        }

        if (!_skinShown || _desktopShown == false)
        {
            return;
        }

        var handle = GetHandle();
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var rect))
        {
            return;
        }

        System.Drawing.Point cursor;
        try
        {
            cursor = System.Windows.Forms.Cursor.Position;
        }
        catch
        {
            return;
        }

        var inside = cursor.X >= rect.Left && cursor.X < rect.Right &&
                     cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        SetHoverPointerInside(inside);
    }

    private void SetHoverPointerInside(bool inside)
    {
        if (_isClosed || _hoverMode == SkinHoverMode.None || _hoverPointerInside == inside)
        {
            return;
        }

        _hoverPointerInside = inside;
        UpdateHoverAlpha(animate: true);
    }

    private void UpdateHoverAlpha(bool animate)
    {
        _targetOpacity = _widgetOpacity * GetEffectiveAlphaFactor();
        if (!_skinShown)
        {
            return;
        }

        if (animate && _fadeDuration > 0)
        {
            StartFadeOpacity(_currentOpacity, _targetOpacity, _fadeDuration, null);
        }
        else if (!_fadeActive)
        {
            ApplyOpacity(_targetOpacity);
        }
    }

    // ---- Opacity / fades ----

    private void ApplyOpacity(double value)
    {
        _currentOpacity = Math.Clamp(value, 0, 1);
        Opacity = _currentOpacity;
        // Rainmeter's layered windows are click-through at zero alpha.
        UpdateWindowClickThrough();
    }

    private void UpdateWindowClickThrough()
    {
        if (_appliedClickThrough is null && GetHandle() == IntPtr.Zero)
        {
            return;
        }

        var handle = GetHandle();
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var passThrough = _clickThrough || (_skinMode && _currentOpacity <= 0.001);
        if (_appliedClickThrough == passThrough)
        {
            return;
        }

        _appliedClickThrough = passThrough;
        OverlayWindowHelper.SetClickThrough(handle, passThrough);
    }

    private void CancelFade()
    {
        if (_fadeTimer != null)
        {
            _fadeTimer.Stop();
            _fadeTimer = null;
        }

        _fadeDone = null;
        _fadeActive = false;
    }

    private void StartFadeOpacity(double from, double to, int durationMs, Action? done)
    {
        CancelFade();
        if (durationMs <= 0)
        {
            ApplyOpacity(to);
            done?.Invoke();
            return;
        }

        _fadeFrom = from;
        _fadeTo = to;
        _fadeStart = DateTime.UtcNow;
        _fadeTotalMs = durationMs;
        _fadeDone = done;
        _fadeActive = true;
        ApplyOpacity(from);

        _fadeTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _fadeTimer.Tick += (_, _) => OnFadeTick();
        _fadeTimer.Start();
    }

    private void OnFadeTick()
    {
        if (_isClosed)
        {
            CancelFade();
            return;
        }

        var elapsed = (DateTime.UtcNow - _fadeStart).TotalMilliseconds;
        if (elapsed >= _fadeTotalMs)
        {
            var target = _fadeTo;
            var done = _fadeDone;
            CancelFade();
            ApplyOpacity(target);
            done?.Invoke();
            return;
        }

        var progress = _fadeTotalMs <= 0 ? 1 : elapsed / _fadeTotalMs;
        // Ease in/out so short fades look smooth.
        var eased = progress * progress * (3 - 2 * progress);
        ApplyOpacity(_fadeFrom + (_fadeTo - _fadeFrom) * eased);
    }

    public void ShowSkin(bool fade)
    {
        if (_isClosed || !_skinMode)
        {
            return;
        }

        _skinShown = true;
        _targetOpacity = _widgetOpacity * GetEffectiveAlphaFactor();
        CancelFade();
        ApplyVisibility();
        if (fade && _fadeDuration > 0)
        {
            StartFadeOpacity(0, _targetOpacity, _fadeDuration, null);
        }
        else
        {
            ApplyOpacity(_targetOpacity);
        }
    }

    public void HideSkin(bool fade)
    {
        if (_isClosed || !_skinMode)
        {
            return;
        }

        CancelFade();
        _skinShown = false;
        if (fade && _fadeDuration > 0 && (_topmostActive || _desktopShown != false))
        {
            StartFadeOpacity(_currentOpacity, 0, _fadeDuration, () =>
            {
                if (_isClosed)
                {
                    return;
                }

                _fadeActive = false;
                ApplyVisibility();
                ApplyOpacity(_targetOpacity);
            });
        }
        else
        {
            ApplyVisibility();
            ApplyOpacity(_targetOpacity);
        }
    }

    public void ToggleSkin(bool fade)
    {
        if (_skinShown)
        {
            HideSkin(fade);
        }
        else
        {
            ShowSkin(fade);
        }
    }

    public void SetAlphaValue(int alpha)
    {
        _alphaFactor = Math.Clamp(alpha, 0, 255) / 255.0;
        _targetOpacity = _widgetOpacity * GetEffectiveAlphaFactor();
        if (_alphaFactor <= 0)
        {
            ClearHoverState(fireLeave: true);
        }

        if (!_fadeActive)
        {
            ApplyOpacity(_targetOpacity);
        }
        else
        {
            UpdateWindowClickThrough();
        }
    }

    public void SetFadeDuration(int milliseconds)
    {
        _fadeDuration = Math.Max(0, milliseconds);
    }

    public void SetUpdateInterval(int milliseconds)
    {
        if (_isClosed)
        {
            return;
        }

        StopUpdateTimer();
        if (milliseconds <= 0)
        {
            return;
        }

        if (_runtime != null)
        {
            StartUpdateTimer(Math.Max(16, milliseconds));
        }
    }

    public void NotifySkinSizeChanged()
    {
        ApplyLayoutSize(force: false);
        _surface?.InvalidateVisual();
    }

    // ---- ISkinHost ----

    public double WindowWidth => _runtime?.SurfaceWidth ?? Width;

    public double WindowHeight => _runtime?.SurfaceHeight ?? Height;

    public void RefreshSkin()
    {
        var callback = _callbacks.Refresh;
        if (callback == null)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (!_isClosed)
            {
                callback(_widget);
            }
        }));
    }

    public void RefreshAllSkins()
    {
        var callback = _callbacks.RefreshAll;
        if (callback == null)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (!_isClosed)
            {
                callback();
            }
        }));
    }

    public void UnloadSkin()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (!_isClosed)
            {
                Close();
            }
        }));
    }

    public void MoveWindow(double x, double y)
    {
        Left = x;
        Top = y;
        NotifyMoved();
    }

    public void SetZPosition(int zPosition)
    {
        if (!_skinMode || _isClosed)
        {
            return;
        }

        var clamped = Math.Clamp(zPosition, -2, 2);
        var wasTopmost = _topmostActive;
        _zPosition = clamped;
        _topmostActive = clamped > 0;

        if (_topmostActive != wasTopmost)
        {
            if (_topmostActive)
            {
                _visibilityManager?.Unregister(this);
                _desktopShown = true;
            }
            else
            {
                _desktopShown = null;
                if (GetHandle() != IntPtr.Zero)
                {
                    _visibilityManager?.Register(this);
                }
            }
        }

        var handle = GetHandle();
        if (handle != IntPtr.Zero)
        {
            Topmost = _topmostActive;
            if (_topmostActive)
            {
                OverlayWindowHelper.SetTopmost(handle, true);
            }
            else if (clamped < 0)
            {
                OverlayWindowHelper.SetTopmost(handle, false);
                NativeMethods.SetWindowPos(
                    handle,
                    NativeMethods.HWND_BOTTOM,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
            else
            {
                OverlayWindowHelper.SetTopmost(handle, false);
            }

            ApplyVisibility();
        }
    }

    public void SetClickThrough(bool value)
    {
        _clickThrough = value;
        UpdateWindowClickThrough();

        if (value && _skinMode)
        {
            ClearHoverState(fireLeave: true);
        }
    }

    public bool GetClickThrough() => _clickThrough;

    public void SetDraggable(bool value) => _draggable = value;

    public bool GetDraggable() => _draggable;

    public void SetSnapEdges(bool value) => _snapEdges = value;

    public bool GetSnapEdges() => _snapEdges;

    public void SetKeepOnScreen(bool value) => _keepOnScreen = value;

    public bool GetKeepOnScreen() => _keepOnScreen;

    public void SetSavePosition(bool value) => _savePosition = value;

    public void ActivateConfig(string config, string file)
    {
        _callbacks.ActivateConfig?.Invoke(config, file);
    }

    public void DeactivateConfig(string config, string file)
    {
        _callbacks.DeactivateConfig?.Invoke(config, file);
    }

    public void ToggleConfig(string config, string file)
    {
        _callbacks.ToggleConfig?.Invoke(config, file);
    }

    public void OpenWidgetsManager()
    {
        _callbacks.OpenWidgetsManager?.Invoke();
    }

    public void WriteClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
        }
        catch
        {
            // Clipboard can be locked by another process; ignore.
        }
    }

    public void FocusSkin()
    {
        try
        {
            Activate();
        }
        catch
        {
            // Activation is best-effort.
        }
    }

    /// <summary>Locks or unlocks the window position; called by the host and context menu.</summary>
    public void SetLocked(bool locked, bool notify = true)
    {
        _locked = locked;
        if (notify)
        {
            _callbacks.LockChanged?.Invoke(_widget, locked);
        }
    }

    private void OnNativeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_locked || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
            _callbacks.Moved?.Invoke(_widget, Left, Top);
        }
        catch (InvalidOperationException)
        {
            // DragMove can fail if the mouse button was released quickly.
        }
    }

    private ContextMenu BuildLegacyMenu()
    {
        var menu = new ContextMenu();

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
            IsChecked = _clickThrough
        };
        clickThroughItem.Click += (_, _) => SetClickThrough(clickThroughItem.IsChecked);

        var closeItem = new MenuItem { Header = "Close widget" };
        closeItem.Click += (_, _) => Close();

        menu.Items.Add(lockPositionItem);
        menu.Items.Add(clickThroughItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(closeItem);
        return menu;
    }

    // ---- Skin mouse handling ----

    private SkinMeter? HitAt(Point point)
    {
        return _runtime?.HitTest(point.X, point.Y);
    }

    private MouseEventInfo BuildMouseInfo(Point point, SkinMeter? meter)
    {
        double targetX = 0;
        double targetY = 0;
        var targetWidth = _runtime?.SurfaceWidth ?? Width;
        var targetHeight = _runtime?.SurfaceHeight ?? Height;
        if (meter != null)
        {
            targetX = meter.X;
            targetY = meter.Y;
            targetWidth = meter.Width;
            targetHeight = meter.Height;
        }

        return new MouseEventInfo
        {
            ScreenX = point.X,
            ScreenY = point.Y,
            LocalX = point.X,
            LocalY = point.Y,
            TargetX = targetX,
            TargetY = targetY,
            TargetWidth = targetWidth,
            TargetHeight = targetHeight
        };
    }

    private bool HasAction(string optionName, SkinMeter? hitMeter)
    {
        return _runtime != null && !string.IsNullOrWhiteSpace(_runtime.GetMouseAction(optionName, hitMeter));
    }

    private void OnSkinMouseMove(object sender, MouseEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        var point = e.GetPosition(SkinHostCanvas);
        _lastMousePoint = point;

        if (_mouseDown && _pressCanDrag && !_dragStarted && e.LeftButton == MouseButtonState.Pressed)
        {
            if (Math.Abs(point.X - _mouseDownPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(point.Y - _mouseDownPoint.Y) >= SystemParameters.MinimumVerticalDragDistance)
            {
                _dragStarted = true;
                _mouseDown = false;
                _pressCanDrag = false;
                if (SkinHostCanvas.IsMouseCaptured)
                {
                    SkinHostCanvas.ReleaseMouseCapture();
                }

                var moved = false;
                try
                {
                    DragMove();
                    moved = true;
                }
                catch (InvalidOperationException)
                {
                    // The button was released before the drag started.
                }

                _mouseDown = false;
                _pressCanDrag = false;
                if (moved)
                {
                    _suppressLeftUp = true;
                    KeepOnScreenAndSnap(snap: true);
                    NotifyMoved();
                }

                return;
            }
        }

        UpdateHover(point);
    }

    private void UpdateHover(Point point)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        var hit = HitAt(point);
        if (_hoverActive && ReferenceEquals(hit, _hoverMeter))
        {
            return;
        }

        if (_hoverActive)
        {
            var old = _hoverMeter;
            _runtime.HandleMouseAction(MouseActionNames.MouseLeave, old, point.X, point.Y);
        }

        _hoverMeter = hit;
        _hoverActive = true;
        if (!_isClosed && _runtime != null)
        {
            _runtime.HandleMouseAction(MouseActionNames.MouseOver, hit, point.X, point.Y);
            UpdateTooltip(hit);
        }
    }

    private void ClearHoverState(bool fireLeave)
    {
        if (!_hoverActive)
        {
            UpdateTooltip(null);
            return;
        }

        var old = _hoverMeter;
        _hoverMeter = null;
        _hoverActive = false;
        if (fireLeave && _runtime != null && !_isClosed)
        {
            _runtime.HandleMouseAction(MouseActionNames.MouseLeave, old, _lastMousePoint.X, _lastMousePoint.Y);
        }

        UpdateTooltip(null);
    }

    private void OnSkinMouseEnter(object sender, MouseEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        SetHoverPointerInside(true);
    }

    private void OnSkinMouseLeave(object sender, MouseEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        SetHoverPointerInside(false);
        ClearHoverState(fireLeave: true);
    }

    private void UpdateTooltip(SkinMeter? hit)
    {
        if (!_skinMode)
        {
            return;
        }

        if (_runtime == null || hit == null)
        {
            SkinHostCanvas.ToolTip = null;
            return;
        }

        var tooltipHidden = hit.ToolTipHidden ?? _runtime.Options.ToolTipHidden;
        if (tooltipHidden)
        {
            SkinHostCanvas.ToolTip = null;
            return;
        }

        var text = hit.GetOption("ToolTipText");
        var title = hit.GetOption("ToolTipTitle");
        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(title))
        {
            SkinHostCanvas.ToolTip = null;
            return;
        }

        var width = hit.GetNumberOption("ToolTipWidth", 1000);
        if (width <= 0 || double.IsNaN(width))
        {
            width = 1000;
        }

        var panel = new StackPanel { MaxWidth = Math.Min(width, 1000) };
        if (!string.IsNullOrWhiteSpace(title))
        {
            panel.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 2)
            });
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            panel.Children.Add(new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var tooltip = new System.Windows.Controls.ToolTip
        {
            Content = panel,
            PlacementTarget = SkinHostCanvas
        };
        SkinHostCanvas.ToolTip = tooltip;
        ToolTipService.SetInitialShowDelay(SkinHostCanvas, 400);
        ToolTipService.SetShowDuration(SkinHostCanvas, 60000);
    }

    private static bool IsCtrlDown()
    {
        return (Keyboard.Modifiers & ModifierKeys.Control) != 0;
    }

    private void OnSkinLeftMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        HandleLeftButtonDown(e.GetPosition(SkinHostCanvas), e.ClickCount, IsCtrlDown());
        e.Handled = true;
    }

    private void HandleLeftButtonDown(Point point, int clickCount, bool ctrl)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        _lastMousePoint = point;
        var hit = HitAt(point);
        _suppressLeftUp = false;

        if (clickCount >= 2)
        {
            // Windows sends a double-click instead of a second button-down;
            // the matching button-up still follows, so keep the button state.
            _mouseDown = true;
            _pressCanDrag = false;
            _dragStarted = false;
            _mouseDownPoint = point;
            if (SkinHostCanvas.IsMouseCaptured)
            {
                SkinHostCanvas.ReleaseMouseCapture();
            }

            if (!ctrl)
            {
                if (!_runtime.HandleMouseAction(MouseActionNames.LeftMouseDoubleClick, hit, point.X, point.Y))
                {
                    _runtime.HandleMouseAction(MouseActionNames.LeftMouseDown, hit, point.X, point.Y);
                }
            }

            return;
        }

        _mouseDown = true;
        _pressCanDrag = _draggable && !_locked && !_clickThrough;
        _dragStarted = false;
        _mouseDownPoint = point;

        if (!ctrl && _runtime.HandleMouseAction(MouseActionNames.LeftMouseDown, hit, point.X, point.Y))
        {
            _pressCanDrag = false;
        }

        if (_pressCanDrag)
        {
            try
            {
                SkinHostCanvas.CaptureMouse();
            }
            catch
            {
                // Capture is optional.
            }
        }
    }

    private void OnSkinLeftMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        if (HandleLeftButtonUp(e.GetPosition(SkinHostCanvas), IsCtrlDown()))
        {
            e.Handled = true;
        }
    }

    private bool HandleLeftButtonUp(Point point, bool ctrl)
    {
        if (_runtime == null || _isClosed)
        {
            return false;
        }

        _lastMousePoint = point;
        if (SkinHostCanvas.IsMouseCaptured)
        {
            SkinHostCanvas.ReleaseMouseCapture();
        }

        if (_suppressLeftUp)
        {
            _suppressLeftUp = false;
            _mouseDown = false;
            _pressCanDrag = false;
            return true;
        }

        if (!_mouseDown)
        {
            _pressCanDrag = false;
            return false;
        }

        _mouseDown = false;
        _pressCanDrag = false;
        var hit = HitAt(point);
        if (!ctrl)
        {
            _runtime.HandleMouseAction(MouseActionNames.LeftMouseUp, hit, point.X, point.Y);
        }

        return true;
    }

    private void OnSkinRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        HandleRightButtonDown(e.GetPosition(SkinHostCanvas), e.ClickCount, IsCtrlDown());
        e.Handled = true;
    }

    private void HandleRightButtonDown(Point point, int clickCount, bool ctrl)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        _lastMousePoint = point;
        var hit = HitAt(point);

        if (ctrl)
        {
            // Holding Ctrl overrides click actions and brings up the normal menu.
            _suppressContextMenuForPress = false;
            return;
        }

        _suppressContextMenuForPress =
            HasAction(MouseActionNames.RightMouseUp, hit) ||
            HasAction(MouseActionNames.RightMouseDown, hit) ||
            HasAction(MouseActionNames.RightMouseDoubleClick, hit);

        if (clickCount >= 2)
        {
            if (!_runtime.HandleMouseAction(MouseActionNames.RightMouseDoubleClick, hit, point.X, point.Y))
            {
                _runtime.HandleMouseAction(MouseActionNames.RightMouseDown, hit, point.X, point.Y);
            }

            return;
        }

        _runtime.HandleMouseAction(MouseActionNames.RightMouseDown, hit, point.X, point.Y);
    }

    private void OnSkinRightMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        HandleRightButtonUp(e.GetPosition(SkinHostCanvas), IsCtrlDown());
        e.Handled = true;
    }

    private void HandleRightButtonUp(Point point, bool ctrl)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        _lastMousePoint = point;
        var hit = HitAt(point);

        if (ctrl)
        {
            ShowSkinContextMenu(point, hit);
            return;
        }

        if (_suppressContextMenuForPress)
        {
            _runtime.HandleMouseAction(MouseActionNames.RightMouseUp, hit, point.X, point.Y);
            return;
        }

        ShowSkinContextMenu(point, hit);
    }

    private void ShowSkinContextMenu(Point point, SkinMeter? hit)
    {
        var menu = BuildSkinContextMenu(point, hit);
        menu.PlacementTarget = SkinHostCanvas;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void OnSkinAnyMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _runtime == null || _isClosed)
        {
            return;
        }

        var point = e.GetPosition(SkinHostCanvas);
        _lastMousePoint = point;
        if (IsCtrlDown())
        {
            e.Handled = true;
            return;
        }

        var hit = HitAt(point);
        if (e.ClickCount >= 2)
        {
            if (!_runtime.HandleMouseAction(MouseActionNames.MiddleMouseDoubleClick, hit, point.X, point.Y))
            {
                _runtime.HandleMouseAction(MouseActionNames.MiddleMouseDown, hit, point.X, point.Y);
            }

            e.Handled = true;
            return;
        }

        _runtime.HandleMouseAction(MouseActionNames.MiddleMouseDown, hit, point.X, point.Y);
        e.Handled = true;
    }

    private void OnSkinAnyMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _runtime == null || _isClosed)
        {
            return;
        }

        var point = e.GetPosition(SkinHostCanvas);
        _lastMousePoint = point;
        if (IsCtrlDown())
        {
            e.Handled = true;
            return;
        }

        var hit = HitAt(point);
        _runtime.HandleMouseAction(MouseActionNames.MiddleMouseUp, hit, point.X, point.Y);
        e.Handled = true;
    }

    private void OnSkinMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        var point = e.GetPosition(SkinHostCanvas);
        _lastMousePoint = point;
        var hit = HitAt(point);
        var action = e.Delta >= 0 ? MouseActionNames.MouseScrollUp : MouseActionNames.MouseScrollDown;
        _runtime.HandleMouseAction(action, hit, point.X, point.Y);
        e.Handled = true;
    }

    private ContextMenu BuildSkinContextMenu(Point point, SkinMeter? meter)
    {
        var menu = new ContextMenu();
        if (_runtime != null)
        {
            var custom = _runtime.Options.ContextItems;
            if (custom.Count > 0)
            {
                foreach (var item in custom)
                {
                    if (item.IsSeparator || string.IsNullOrWhiteSpace(item.Title))
                    {
                        menu.Items.Add(new Separator());
                        continue;
                    }

                    var action = item.Action;
                    var menuItem = new MenuItem { Header = item.Title };
                    var localPoint = point;
                    var target = meter;
                    menuItem.Click += (_, _) =>
                    {
                        if (!_isClosed && _runtime != null)
                        {
                            _runtime.ExecuteAction(action, BuildMouseInfo(localPoint, target), target, null);
                        }
                    };
                    menu.Items.Add(menuItem);
                }

                menu.Items.Add(new Separator());
            }
        }

        var lockItem = new MenuItem
        {
            Header = "Lock position",
            IsCheckable = true,
            IsChecked = _locked
        };
        lockItem.Click += (_, _) => SetLocked(lockItem.IsChecked);

        var clickItem = new MenuItem
        {
            Header = "Click-through",
            IsCheckable = true,
            IsChecked = _clickThrough
        };
        clickItem.Click += (_, _) => SetClickThrough(clickItem.IsChecked);

        menu.Items.Add(lockItem);
        menu.Items.Add(clickItem);

        if (_callbacks.Refresh != null)
        {
            var refreshItem = new MenuItem { Header = "Refresh skin" };
            refreshItem.Click += (_, _) => _callbacks.Refresh?.Invoke(_widget);
            menu.Items.Add(refreshItem);
        }

        menu.Items.Add(new Separator());
        var closeItem = new MenuItem { Header = "Close widget" };
        closeItem.Click += (_, _) => Close();
        menu.Items.Add(closeItem);
        return menu;
    }

    // ---- InputText overlay ----

    private void OnRuntimeInputRequested(SkinMeasure measure, string args)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => OnRuntimeInputRequested(measure, args)));
            return;
        }

        ShowInputBox(measure, args);
    }

    private void ShowInputBox(SkinMeasure measure, string args)
    {
        if (_runtime == null || _isClosed)
        {
            return;
        }

        ClearInputBox();

        var x = measure.GetNumberOption("X", 0) - _runtime.ContentOffsetX;
        var y = measure.GetNumberOption("Y", 0) - _runtime.ContentOffsetY;
        var width = measure.GetNumberOption("W", 100);
        if (width <= 0)
        {
            width = 100;
        }

        var height = measure.GetNumberOption("H", 20);
        if (height <= 0)
        {
            height = 20;
        }

        var face = SkinDocument.StripQuotes(measure.GetOption("FontFace"));
        if (string.IsNullOrWhiteSpace(face))
        {
            face = "Segoe UI";
        }

        var fontSize = measure.GetNumberOption("FontSize", 10);
        if (fontSize <= 0)
        {
            fontSize = 10;
        }

        var fontSizeDip = Math.Max(6, fontSize * 96.0 / 72.0);
        var fontColorText = SkinDocument.StripQuotes(measure.GetOption("FontColor"));
        var foreground = string.IsNullOrWhiteSpace(fontColorText)
            ? Colors.Black
            : SkinColors.Parse(fontColorText, Colors.Black);
        var solidColorText = SkinDocument.StripQuotes(measure.GetOption("SolidColor"));
        var background = string.IsNullOrWhiteSpace(solidColorText)
            ? Colors.Transparent
            : SkinColors.Parse(solidColorText, Colors.Transparent);

        var align = SkinDocument.StripQuotes(measure.GetOption("StringAlign"));
        var textAlign = align.Contains("CENTER", StringComparison.OrdinalIgnoreCase)
            ? TextAlignment.Center
            : align.Contains("RIGHT", StringComparison.OrdinalIgnoreCase)
                ? TextAlignment.Right
                : TextAlignment.Left;

        var defaultValue = SkinDocument.StripQuotes(measure.GetOption("DefaultValue"));
        var foregroundBrush = new SolidColorBrush(foreground);
        var box = new TextBox
        {
            Width = width,
            Height = height,
            Text = defaultValue,
            FontFamily = SkinFontResolver.Resolve(face, _runtime.FontsDirectory),
            FontSize = fontSizeDip,
            Foreground = foregroundBrush,
            Background = new SolidColorBrush(background),
            CaretBrush = foregroundBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            TextAlignment = textAlign,
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = false,
            AcceptsTab = false
        };

        if (measure.HasOption("InputLimit"))
        {
            var limit = measure.GetIntOption("InputLimit", 0);
            if (limit > 0)
            {
                box.MaxLength = limit;
            }
        }

        Canvas.SetLeft(box, x);
        Canvas.SetTop(box, y);
        SkinHostCanvas.Children.Add(box);
        _inputBox = box;
        _inputMeasure = measure;
        _inputArgs = args;

        box.KeyDown += OnInputBoxKeyDown;
        box.LostKeyboardFocus += OnInputBoxLostFocus;

        try
        {
            Activate();
        }
        catch
        {
            // The window may already be active.
        }

        box.Focus();
        Keyboard.Focus(box);
        box.SelectAll();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_inputBox == box && !_isClosed)
            {
                box.Focus();
                Keyboard.Focus(box);
                box.SelectAll();
            }
        }));
    }

    private void OnInputBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (_inputBox != sender)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            CommitInputBox();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DismissInputBox(runCancel: true);
            e.Handled = true;
        }
    }

    private void OnInputBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_inputBox != sender)
        {
            return;
        }

        var measure = _inputMeasure;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_inputBox != sender || _inputMeasure == null)
            {
                return;
            }

            if (measure != null && measure.GetBoolOption("FocusDismiss"))
            {
                DismissInputBox(runCancel: false);
            }
        }));
    }

    private void CommitInputBox()
    {
        var box = _inputBox;
        var measure = _inputMeasure;
        if (box == null || measure == null)
        {
            return;
        }

        var value = box.Text;
        ClearInputBox();
        _runtime?.ExecuteAction(measure.GetRaw("Command1"), null, null, measure, value);
    }

    private void DismissInputBox(bool runCancel)
    {
        var box = _inputBox;
        var measure = _inputMeasure;
        if (box == null || measure == null)
        {
            return;
        }

        var value = box.Text;
        ClearInputBox();
        if (runCancel)
        {
            var command = measure.GetRaw("Command2");
            if (!string.IsNullOrWhiteSpace(command))
            {
                _runtime?.ExecuteAction(command, null, null, measure, value);
            }
        }
    }

    private void ClearInputBox()
    {
        var box = _inputBox;
        _inputBox = null;
        _inputMeasure = null;
        _inputArgs = string.Empty;
        if (box == null)
        {
            return;
        }

        box.KeyDown -= OnInputBoxKeyDown;
        box.LostKeyboardFocus -= OnInputBoxLostFocus;
        SkinHostCanvas.Children.Remove(box);
    }
}
