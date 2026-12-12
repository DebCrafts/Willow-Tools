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
    private readonly DispatcherTimer _opacityTimer;
    private bool _loading;
    private bool _opacityDirty;
    private CommonTaskbarMode _mode = CommonTaskbarMode.None;
    private int _opacity = 100;
    private string _color = "#0B0F0C";

    public TaskbarPage()
    {
        InitializeComponent();

        ModeCombo.ItemsSource = Ui.ModeOptions;

        _opacityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _opacityTimer.Tick += OnOpacityTimerTick;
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
            ShowStatus(false, "Willow Core is offline", "Taskbar controls could not be loaded.");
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

        try
        {
            var result = await _client.SetTaskbarModeAsync(option.Value);
            if (!result.Success)
            {
                ShowStatus(false, "Could not change the taskbar style", result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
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

        _opacityDirty = true;
        _opacityTimer.Stop();
        _opacityTimer.Start();
    }

    private async void OnOpacityTimerTick(object? sender, object e)
    {
        _opacityTimer.Stop();
        if (!_opacityDirty)
        {
            return;
        }

        _opacityDirty = false;
        try
        {
            var result = await _client.SetTaskbarOpacityAsync(_opacity);
            if (!result.Success)
            {
                ShowStatus(false, "Could not change opacity", result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnApplyColorClick(object sender, RoutedEventArgs e)
    {
        if (!Ui.TryParseColor(ColorBox.Text, out _))
        {
            ShowStatus(false, "That colour is not valid", "Use a hex value such as #0B0F0C or #1B3527.");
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

        OperationResult result;
        try
        {
            result = await _client.MatchTaskbarColorAsync();
        }
        catch (Exception ex)
        {
            window?.RestoreFromCapture();
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
            return;
        }

        window?.RestoreFromCapture();

        if (!result.Success)
        {
            ShowStatus(false, "Could not match the wallpaper", result.Message);
            return;
        }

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

            ShowStatus(true, "Matched to your wallpaper", result.Message);
        }
        catch (Exception ex)
        {
            _loading = false;
            ShowStatus(false, "Matched, but could not refresh the controls", ex.Message);
        }
    }

    private async Task ApplyColorAsync(string hex)
    {
        try
        {
            var result = await _client.SetTaskbarColorAsync(hex);
            if (result.Success)
            {
                _color = hex.StartsWith('#') ? hex : "#" + hex;
                ColorBox.Text = _color;
                UpdatePreview();

                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "Tint updated";
                StatusBar.Message = $"The taskbar tint is now {_color.ToUpperInvariant()}.";
                StatusBar.IsOpen = true;
            }
            else
            {
                ShowStatus(false, "Could not change the tint", result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnAutoHideToggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        try
        {
            var result = await _client.SetTaskbarAutoHideAsync(AutoHideToggle.IsOn);
            if (!result.Success)
            {
                ShowStatus(false, "Could not update auto-hide", result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnHideTaskbarToggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var visible = !HideTaskbarToggle.IsOn;
        try
        {
            var result = await _client.SetTaskbarVisibleAsync(visible);
            if (result.Success)
            {
                if (!visible)
                {
                    ShowStatus(
                        true,
                        "Taskbar hidden",
                        "Willow is still running. Use Restore taskbar now or the tray icon to bring it back.");
                }
                else
                {
                    StatusBar.IsOpen = false;
                }
            }
            else
            {
                ShowStatus(false, "Could not change taskbar visibility", result.Message);
            }
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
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

            ShowStatus(true, "Taskbar restored", "The Windows taskbar is back to its native appearance.");
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not restore the taskbar", ex.Message);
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

    private void ShowStatus(bool success, string title, string message)
    {
        StatusBar.Severity = success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
