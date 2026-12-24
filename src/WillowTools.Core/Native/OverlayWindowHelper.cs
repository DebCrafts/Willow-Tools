namespace WillowTools.Core.Native;

/// <summary>
/// Shared Win32 chrome for Willow's overlay surfaces (live wallpapers,
/// offscreen preview hosts and desktop widgets): tool-window/no-activate
/// style bits, topmost z-order and click-through.
/// </summary>
internal static class OverlayWindowHelper
{
    public const int ExtendedOverlayStyle =
        NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;

    /// <summary>
    /// Marks a hosted window as a non-activating tool window so it stays out
    /// of the taskbar and Alt+Tab.
    /// </summary>
    public static void ApplyOverlayStyle(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        style |= ExtendedOverlayStyle;
        NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, style);
    }

    /// <summary>
    /// Toggles click-through while preserving the existing overlay style.
    /// Disabling removes the no-activate bit added alongside click-through.
    /// </summary>
    public static void SetClickThrough(IntPtr handle, bool enabled)
    {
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

    /// <summary>
    /// Raises or lowers an overlay in the z-order without moving, resizing
    /// or activating it.
    /// </summary>
    public static void SetTopmost(IntPtr handle, bool topmost)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            handle,
            topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Hides an overlay while another app is in front. The window stays alive
    /// so widget timers keep running in the background and the same surface
    /// can be shown again when the desktop returns.
    /// </summary>
    public static void HideOverlay(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // Hide first so clearing topmost cannot flash the window in front.
        NativeMethods.ShowWindow(handle, NativeMethods.SW_HIDE);
        SetTopmost(handle, false);
    }

    /// <summary>
    /// Restores a hidden desktop overlay above the wallpaper without stealing
    /// focus from the active desktop or Willow window.
    /// </summary>
    public static void ShowOverlay(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        SetTopmost(handle, true);
        NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOWNOACTIVATE);
    }
}
