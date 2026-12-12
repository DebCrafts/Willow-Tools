using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Common;
using WillowTools.Grpc.Client;
using Windows.Storage.Pickers;
using WinRT.Interop;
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
            CheckUpdatesToggle.IsOn = _settings.CheckUpdates;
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
            ShowStatus(false, "Willow Core is offline", "Settings could not be loaded.");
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

        try
        {
            var result = await _client.UpdateSettingsAsync(_settings);
            if (!result.Success)
            {
                ShowStatus(false, "Could not save settings", result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnStartWithWindowsToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings == null)
        {
            return;
        }

        _settings.StartWithWindows = StartWithWindowsToggle.IsOn;
        await SaveAsync();
    }

    private async void OnCheckUpdatesToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _settings == null)
        {
            return;
        }

        _settings.CheckUpdates = CheckUpdatesToggle.IsOn;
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
            var picker = new FileSavePicker
            {
                SuggestedFileName = "willow-settings",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add("JSON settings", new List<string> { ".json" });

            InitializePicker(picker);
            var file = await picker.PickSaveFileAsync();
            if (file == null)
            {
                return;
            }

            var json = await _client.ExportSettingsAsync();
            await File.WriteAllTextAsync(file.Path, json);
            ShowStatus(true, "Settings exported", $"Saved to {file.Path}");
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not export settings", ex.Message);
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            InitializePicker(picker);
            var file = await picker.PickSingleFileAsync();
            if (file == null)
            {
                return;
            }

            var json = await File.ReadAllTextAsync(file.Path);
            var result = await _client.ImportSettingsAsync(json);
            if (!result.Success)
            {
                ShowStatus(false, "Could not import settings", result.Message);
                return;
            }

            await LoadAsync();
            ShowStatus(true, "Settings imported", "Your preferences have been applied.");
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not import settings", ex.Message);
        }
    }

    private async void OnResetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Reset Willow settings?",
            Content = "Playback, taskbar, widget and startup preferences return to their defaults. Your wallpapers and imported skins are kept.",
            PrimaryButtonText = "Reset settings",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            var result = await _client.ResetSettingsAsync();
            if (!result.Success)
            {
                ShowStatus(false, "Could not reset settings", result.Message);
                return;
            }

            await LoadAsync();
            ShowStatus(true, "Settings reset", "Willow is back to its default behaviour.");
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reset settings", ex.Message);
        }
    }

    private void OnOpenLibraryClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.Logs);
    }

    private void OnGitHubClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenUrl("https://github.com/DebCrafts/Willow-Tools");
    }

    private void InitializePicker(object picker)
    {
        var window = ((App)Application.Current).MainWindowInstance;
        if (window == null)
        {
            return;
        }

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
    }

    private void ShowStatus(bool success, string title, string message)
    {
        StatusBar.Severity = success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
