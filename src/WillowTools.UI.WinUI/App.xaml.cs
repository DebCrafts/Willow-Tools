using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using WillowTools.Common;
using WillowTools.Grpc.Client;

namespace WillowTools.UI.WinUI;

/// <summary>
/// WinUI dashboard for Willow Tools. The dashboard is a thin client: all
/// desktop changes are executed by the Core process over a named pipe.
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// Shared Core client used by every page.
    /// </summary>
    public WillowClient Client { get; private set; } = null!;

    /// <summary>
    /// The dashboard window, used by pages to update the status pill and
    /// navigate between sections.
    /// </summary>
    public MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            LogError(e.Exception);
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Client = new WillowClient();
        MainWindowInstance = new MainWindow(Client);
        MainWindowInstance.Activate();

        var page = ParsePageArgument();
        _ = ConnectAsync(page);
    }

    /// <summary>
    /// Applies the saved dashboard theme to the live window. Wallpapers and
    /// widgets are unaffected; this only skins the dashboard itself.
    /// </summary>
    public void ApplyTheme(string? theme)
    {
        var elementTheme = theme?.Trim().ToLowerInvariant() switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        MainWindowInstance?.ApplyTheme(elementTheme);
    }

    /// <summary>
    /// Reads the theme preference from Willow Core and applies it. Safe to
    /// call after a profile switch, since profiles store their own theme.
    /// </summary>
    public async Task ApplyThemeFromSettingsAsync()
    {
        try
        {
            var settings = await Client.GetSettingsAsync();
            ApplyTheme(settings.Theme);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not apply the dashboard theme: {ex.Message}");
        }
    }

    private async Task ConnectAsync(string? page)
    {
        if (MainWindowInstance == null)
        {
            return;
        }

        await MainWindowInstance.ConnectAsync(page);
        await ApplyThemeFromSettingsAsync();
    }

    private static string? ParsePageArgument()
    {
        var arguments = Environment.GetCommandLineArgs();
        for (var i = 1; i < arguments.Length - 1; i++)
        {
            if (arguments[i].Equals("--page", StringComparison.OrdinalIgnoreCase))
            {
                return arguments[i + 1].ToLowerInvariant();
            }
        }

        return null;
    }

    private static void LogError(Exception exception)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            File.AppendAllText(
                Path.Combine(AppPaths.Logs, "ui.log"),
                $"{DateTimeOffset.Now:O} {exception}\n");
        }
        catch
        {
            Debug.WriteLine(exception);
        }
    }
}
