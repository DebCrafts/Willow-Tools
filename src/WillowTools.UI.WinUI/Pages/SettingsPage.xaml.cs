using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Common;
using WillowTools.Grpc.Client;
using Windows.Storage.Pickers;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly int[] FpsValues = { 30, 60, 90, 120, 144, 0 };
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private GrpcCommon.SettingsModel? _settings;
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        AboutVersionText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0"} preview · Core + WinUI dashboard";

        SizeChanged += (_, _) => UpdateResponsiveLayout();
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        var stacked = ActualWidth < 660;

        MaintenanceActions.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;
        foreach (var button in MaintenanceActions.Children.OfType<Button>())
        {
            button.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        try
        {
            _settings = await _client.GetSettingsAsync();

            StartWithWindowsToggle.IsOn = _settings.StartWithWindows;
            OpenDashboardToggle.IsOn = !_settings.StartMinimized;
            OpenDashboardToggle.IsEnabled = _settings.StartWithWindows;
            PauseFullscreenToggle.IsOn = _settings.PauseOnFullscreen;
            PauseBatteryToggle.IsOn = _settings.PauseOnBattery;

            var fpsLabels = new[] { "30 fps", "60 fps", "90 fps", "120 fps", "144 fps", "Unlimited" };
            MaxFpsCombo.ItemsSource = fpsLabels;
            var index = Array.IndexOf(FpsValues, _settings.MaxFps);
            MaxFpsCombo.SelectedIndex = index >= 0 ? index : 1;

            ThemeCombo.SelectedIndex = _settings.Theme?.ToLowerInvariant() switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0
            };

            ((App)Application.Current).ApplyTheme(_settings.Theme);

            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Ui.ShowStatus(StatusBar, false, "Willow Core is offline", "Settings could not be loaded.");
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task SaveAsync()
    {
        if (_settings == null)
        {
            return;
        }

        await Ui.RunCoreAsync(StatusBar, "Could not save settings", () => _client.UpdateSettingsAsync(_settings));
    }

    private async void OnStartWithWindowsToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings == null)
        {
            return;
        }

        _settings.StartWithWindows = StartWithWindowsToggle.IsOn;
        OpenDashboardToggle.IsEnabled = StartWithWindowsToggle.IsOn;
        await SaveAsync();
    }

    private async void OnOpenDashboardToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings == null)
        {
            return;
        }

        _settings.StartMinimized = !OpenDashboardToggle.IsOn;
        await SaveAsync();
    }

    private async void OnPauseFullscreenToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings == null)
        {
            return;
        }

        _settings.PauseOnFullscreen = PauseFullscreenToggle.IsOn;
        await SaveAsync();
    }

    private async void OnPauseBatteryToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings == null)
        {
            return;
        }

        _settings.PauseOnBattery = PauseBatteryToggle.IsOn;
        await SaveAsync();
    }

    private async void OnMaxFpsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _settings == null || MaxFpsCombo.SelectedIndex < 0)
        {
            return;
        }

        _settings.MaxFps = FpsValues[MaxFpsCombo.SelectedIndex];
        await SaveAsync();
    }

    private async void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _settings == null || ThemeCombo.SelectedIndex < 0)
        {
            return;
        }

        _settings.Theme = ThemeCombo.SelectedIndex switch
        {
            1 => "light",
            2 => "dark",
            _ => "system"
        };

        await SaveAsync();
        ((App)Application.Current).ApplyTheme(_settings.Theme);
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await Ui.PickSaveFileAsync(
                "willow-settings",
                "JSON settings",
                PickerLocationId.DocumentsLibrary,
                ".json");
            if (file == null)
            {
                return;
            }

            var json = await _client.ExportSettingsAsync();
            await File.WriteAllTextAsync(file.Path, json);
            Ui.ShowStatus(StatusBar, true, "Settings exported", $"Saved to {file.Path}");
        }
        catch (Exception ex)
        {
            Ui.ShowStatus(StatusBar, false, "Could not export settings", ex.Message);
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await Ui.PickFileAsync(PickerLocationId.DocumentsLibrary, ".json");
            if (file == null)
            {
                return;
            }

            var json = await File.ReadAllTextAsync(file.Path);

            await Ui.RunCoreAsync(
                StatusBar,
                "Could not import settings",
                () => _client.ImportSettingsAsync(json),
                "Settings imported",
                "Your preferences have been applied.",
                LoadAsync);
        }
        catch (Exception ex)
        {
            Ui.ShowStatus(StatusBar, false, "Could not import settings", ex.Message);
        }
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (!await Ui.ConfirmAsync(
                this,
                "Reset Willow settings?",
                "Playback, taskbar, widget and startup preferences return to their defaults. Your wallpapers and imported skins are kept.",
                "Reset settings",
                "Cancel"))
        {
            return;
        }

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not reset settings",
            () => _client.ResetSettingsAsync(),
            "Settings reset",
            "Willow is back to its default behaviour.",
            LoadAsync);
    }

    private void OnOpenLibraryClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.Logs);
    }

    private async void OnReconnectCoreClick(object sender, RoutedEventArgs e)
    {
        ReconnectCoreButton.IsEnabled = false;
        ReconnectCoreButton.Content = "Connecting…";
        try
        {
            var connected = await _client.EnsureCoreAsync(TimeSpan.FromSeconds(25));
            if (connected)
            {
                Ui.ShowStatus(StatusBar, true, "Core reconnected", "Willow Core is now running and connected.");
            }
            else
            {
                Ui.ShowStatus(StatusBar, false, "Could not connect", "Willow Core did not respond. Check the logs for details.");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Ui.ShowStatus(StatusBar, false, "Connection failed", ex.Message);
        }
        finally
        {
            ReconnectCoreButton.IsEnabled = true;
            ReconnectCoreButton.Content = "Reconnect Core";
        }
    }

    private void OnGitHubClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenUrl("https://github.com/DebCrafts/Willow-Tools");
    }
}
