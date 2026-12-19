using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using WillowTools.Common;
using WillowTools.Common.Services;
using WillowTools.Core.Native;

namespace WillowTools.Core.Shell;

/// <summary>
/// Tray presence for the headless Core process: open the UI, restore the
/// taskbar, or exit the suite.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int RestoreTaskbarHotkeyId = 0x5749;
    private const uint RestoreTaskbarKey = 0x54;

    private readonly NotifyIcon _notifyIcon;
    private readonly ITaskbarManager _taskbarManager;
    private readonly ILogger<TrayIcon> _logger;
    private bool _hotkeyRegistered;
    private bool _disposed;

    public TrayIcon(ITaskbarManager taskbarManager, ILogger<TrayIcon> logger)
    {
        _taskbarManager = taskbarManager;
        _logger = logger;

        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Open Willow Tools", null, (_, _) => OpenUi());
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripMenuItem("Wallpaper library", null, (_, _) => OpenLibrary()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Restore taskbar", null, async (_, _) => await RestoreTaskbarAsync()));
        menu.Items.Add(new ToolStripMenuItem("Open logs", null, (_, _) => OpenFolder(AppPaths.Logs)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit Willow Tools", null, (_, _) => System.Windows.Application.Current?.Shutdown()));

        _notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Willow Tools",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => OpenUi();

        _hotkeyRegistered = NativeMethods.RegisterHotKey(
            IntPtr.Zero,
            RestoreTaskbarHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT,
            RestoreTaskbarKey);

        if (_hotkeyRegistered)
        {
            ComponentDispatcher.ThreadPreprocessMessage += OnThreadPreprocessMessage;
        }
        else
        {
            _logger.LogWarning("Ctrl+Alt+Shift+T is already in use; the taskbar rescue shortcut is unavailable");
        }

        // Only show balloon tip on first run
        var firstRun = !Registry.CurrentUser.OpenSubKey(@"Software\WillowTools", false)?.GetValue("FirstRunShown")?.Equals(true) ?? true;
        if (firstRun)
        {
            _notifyIcon.BalloonTipTitle = "Willow Tools is running";
            _notifyIcon.BalloonTipText = "Your desktop, widgets and taskbar are ready. Double-click the tray icon to open the dashboard.";
            _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
            _notifyIcon.ShowBalloonTip(2500);
            
            // Mark first run as shown
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\WillowTools");
            key.SetValue("FirstRunShown", true);
        }
    }

    private void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)
    {
        if (msg.message != NativeMethods.WM_HOTKEY ||
            msg.wParam.ToInt32() != RestoreTaskbarHotkeyId)
        {
            return;
        }

        handled = true;
        _ = RestoreTaskbarAsync();
    }

    private void OpenUi()
    {
        var path = AppPaths.FindProjectExecutable("WillowTools.UI.WinUI", "WILLOWTOOLS_UI_PATH");
        if (!AppPaths.TryStartExecutable(path))
        {
            MessageBox.Show(
                "The Willow Tools dashboard could not be found. Build WillowTools.UI.WinUI and try again.",
                "Willow Tools",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _logger.LogDebug("Opened the Willow Tools dashboard");
    }

    private static void OpenLibrary()
    {
        Directory.CreateDirectory(AppPaths.WallpaperLibrary);
        OpenFolder(AppPaths.WallpaperLibrary);
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex.Message);
        }
    }

    private async Task RestoreTaskbarAsync()
    {
        try
        {
            await _taskbarManager.SetVisibleAsync(true);
            await _taskbarManager.SetAutoHideAsync(false);
            await _taskbarManager.SetModeAsync(TaskbarMode.None);
            await _taskbarManager.SetOpacityAsync(100);
            _notifyIcon.ShowBalloonTip(1500, "Willow Tools", "The taskbar has been restored.", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not restore the taskbar from the tray menu");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hotkeyRegistered)
        {
            ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
            NativeMethods.UnregisterHotKey(IntPtr.Zero, RestoreTaskbarHotkeyId);
            _hotkeyRegistered = false;
        }

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
