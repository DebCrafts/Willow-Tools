using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Common;
using WillowTools.Common.Services;
using WillowTools.Grpc.Client;
using CommonTaskbarMode = WillowTools.Common.Services.TaskbarMode;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class TaskbarPage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly Ui.Debouncer _opacityDebouncer;
    private bool _loading;
    private CommonTaskbarMode _mode = CommonTaskbarMode.None;
    private int _opacity = 100;
    private string _color = "#0B0F0C";

    public TaskbarPage()
    {
        InitializeComponent();

        ModeCombo.ItemsSource = Ui.ModeOptions;

        _opacityDebouncer = new Ui.Debouncer(TimeSpan.FromMilliseconds(180));

        SizeChanged += OnPageSizeChanged;
        UpdateLayoutMode();
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLayoutMode();
    }

    private void UpdateLayoutMode()
    {
        var stacked = ActualWidth < 900;
        var mini = ActualWidth < 620;

        Grid.SetRow(TaskbarLeftColumn, 0);
        Grid.SetColumn(TaskbarLeftColumn, 0);
        Grid.SetColumnSpan(TaskbarLeftColumn, stacked ? 2 : 1);
        Grid.SetRow(TaskbarRightColumn, stacked ? 1 : 0);
        Grid.SetColumn(TaskbarRightColumn, stacked ? 0 : 1);
        Grid.SetColumnSpan(TaskbarRightColumn, stacked ? 2 : 1);

        QuickTintsLabel.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;
        MatchWallpaperText.Text = mini ? "Match" : "Match wallpaper";
        MatchWallpaperButton.Padding = mini ? new Thickness(10, 0, 10, 0) : new Thickness(12, 0, 12, 0);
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
            var state = await _client.GetTaskbarStateAsync();

            _mode = (CommonTaskbarMode)(int)state.Mode;
            _opacity = Math.Clamp(state.Opacity, 0, 100);
            _color = string.IsNullOrWhiteSpace(state.Color) ? "#0B0F0C" : state.Color;

            ModeCombo.SelectedItem = Ui.ModeOptions.FirstOrDefault(o => o.Value == _mode) ?? Ui.ModeOptions[0];
            OpacitySlider.Value = _opacity;
            OpacityValueText.Text = $"{_opacity}%";
            ColorBox.Text = _color;
            AutoHideToggle.IsOn = state.AutoHide;
            HideTaskbarToggle.IsOn = !state.IsVisible;

            ModeDescription.Text = (ModeCombo.SelectedItem as ModeOption)?.Description ?? string.Empty;
            UpdatePreview();
            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Ui.ShowStatus(StatusBar, false, "Willow Core is offline", "Taskbar controls could not be loaded.");
        }
        finally
        {
            _loading = false;
        }
    }

    private async void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ModeCombo.SelectedItem is not ModeOption option)
        {
            return;
        }

        _mode = option.Value;
        ModeDescription.Text = option.Description;
        UpdatePreview();

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not change the taskbar style",
            () => _client.SetTaskbarModeAsync(option.Value));
    }

    private void OnOpacityChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _opacity = (int)Math.Round(e.NewValue);
        OpacityValueText.Text = $"{_opacity}%";
        UpdatePreview();

        if (_loading)
        {
            return;
        }

        _opacityDebouncer.Start(() =>
        {
            _ = Ui.RunCoreAsync(
                StatusBar,
                "Could not change opacity",
                () => _client.SetTaskbarOpacityAsync(_opacity));
        });
    }

    private async void OnApplyColorClick(object sender, RoutedEventArgs e)
    {
        if (!Ui.TryParseColor(ColorBox.Text, out _))
        {
            Ui.ShowStatus(StatusBar, false, "That colour is not valid", "Use a hex value such as #0B0F0C or #1B3527.");
            return;
        }

        await ApplyColorAsync(ColorBox.Text.Trim());
    }

    private async void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string hex)
        {
            return;
        }

        ColorBox.Text = hex;
        await ApplyColorAsync(hex);
    }

    private async void OnMatchWallpaperClick(object sender, RoutedEventArgs e)
    {
        var window = ((App)Application.Current).MainWindowInstance;
        window?.MinimizeForCapture();
        await Task.Delay(450);

        var ok = await Ui.RunCoreAsync(
            StatusBar,
            "Could not match the wallpaper",
            () => _client.MatchTaskbarColorAsync(),
            null, null,
            async () =>
            {
                window?.RestoreFromCapture();

                try
                {
                    var state = await _client.GetTaskbarStateAsync();
                    _loading = true;
                    _mode = (CommonTaskbarMode)(int)state.Mode;
                    _opacity = Math.Clamp(state.Opacity, 0, 100);
                    _color = string.IsNullOrWhiteSpace(state.Color) ? _color : state.Color;
                    ModeCombo.SelectedItem = Ui.ModeOptions.FirstOrDefault(o => o.Value == _mode) ?? Ui.ModeOptions[0];
                    OpacitySlider.Value = _opacity;
                    OpacityValueText.Text = $"{_opacity}%";
                    ColorBox.Text = _color;
                    UpdatePreview();
                    _loading = false;

                    Ui.ShowStatus(StatusBar, true, "Matched to your wallpaper", "Colour extracted from your wallpaper.");
                }
                catch (Exception ex)
                {
                    _loading = false;
                    Ui.ShowStatus(StatusBar, false, "Matched, but could not refresh the controls", ex.Message);
                }
            });

        if (!ok)
        {
            window?.RestoreFromCapture();
        }
    }

    private async Task ApplyColorAsync(string hex)
    {
        await Ui.RunCoreAsync(
            StatusBar,
            "Could not change the tint",
            () => _client.SetTaskbarColorAsync(hex),
            "Tint updated",
            $"The taskbar tint is now {hex.ToUpperInvariant()}.",
            () =>
            {
                _color = hex.StartsWith('#') ? hex : "#" + hex;
                ColorBox.Text = _color;
                UpdatePreview();
                return Task.CompletedTask;
            });
    }

    private async void OnAutoHideToggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not update auto-hide",
            () => _client.SetTaskbarAutoHideAsync(AutoHideToggle.IsOn));
    }

    private async void OnHideTaskbarToggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var visible = !HideTaskbarToggle.IsOn;

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not change taskbar visibility",
            () => _client.SetTaskbarVisibleAsync(visible),
            visible ? null : "Taskbar hidden",
            visible ? null : "Willow is still running. Use Restore taskbar now or the tray icon to bring it back.",
            () =>
            {
                if (visible)
                {
                    StatusBar.IsOpen = false;
                }
                return Task.CompletedTask;
            });
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _client.SetTaskbarVisibleAsync(true);
            await _client.SetTaskbarAutoHideAsync(false);
            await _client.SetTaskbarModeAsync(CommonTaskbarMode.None);
            await _client.SetTaskbarOpacityAsync(100);

            HideTaskbarToggle.IsOn = false;
            AutoHideToggle.IsOn = false;
            _mode = CommonTaskbarMode.None;
            _opacity = 100;
            ModeCombo.SelectedItem = Ui.ModeOptions[0];
            OpacitySlider.Value = 100;
            UpdatePreview();

            Ui.ShowStatus(StatusBar, true, "Taskbar restored", "The Windows taskbar is back to its native appearance.");
        }
        catch (Exception ex)
        {
            Ui.ShowStatus(StatusBar, false, "Could not restore the taskbar", ex.Message);
        }
    }

    private void UpdatePreview()
    {
        var color = Ui.ParseColor(_color, Windows.UI.Color.FromArgb(255, 11, 15, 12));

        var opacityFactor = _opacity / 100.0;
        var modeFactor = _mode switch
        {
            CommonTaskbarMode.Clear => 0.45,
            CommonTaskbarMode.Blur => 0.70,
            CommonTaskbarMode.Acrylic => 0.85,
            CommonTaskbarMode.Fluent => 0.78,
            CommonTaskbarMode.Wallpaper => 0.55,
            _ => 1.0
        };

        var alpha = (byte)Math.Clamp((int)Math.Round(opacityFactor * modeFactor * 255), 0, 255);
        var preview = Windows.UI.Color.FromArgb(alpha, color.R, color.G, color.B);

        TaskbarPreview.Background = new SolidColorBrush(preview);
        TintSwatch.Background = new SolidColorBrush(color);
        PreviewModeLabel.Text = $"{Ui.FriendlyMode(_mode)} · {_opacity}%";
    }
}
