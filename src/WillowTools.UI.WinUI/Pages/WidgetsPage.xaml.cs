using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Grpc.Client;
using Windows.Storage.Pickers;
using WinRT.Interop;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class WidgetsPage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly ObservableCollection<WidgetCardItem> _items = new();
    private bool _loading;

    public WidgetsPage()
    {
        InitializeComponent();
        WidgetItems.ItemsSource = _items;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_loading)
        {
            return;
        }

        _loading = true;
        try
        {
            var displays = await _client.GetDisplaysAsync();
            var widgets = await _client.GetWidgetsAsync();

            var selected = (WidgetMonitorPicker.SelectedItem as MonitorOption)?.Index ?? 0;
            var options = displays
                .OrderBy(d => d.Index)
                .Select(d => new MonitorOption(d.Index, Ui.MonitorLabel(d)))
                .ToList();
            WidgetMonitorPicker.ItemsSource = options;
            if (options.Count > 0)
            {
                WidgetMonitorPicker.SelectedIndex = Math.Clamp(selected, 0, options.Count - 1);
            }

            _items.Clear();
            foreach (var widget in widgets.OrderBy(w => w.Type == "rainmeter" ? 1 : 0).ThenBy(w => w.Name))
            {
                _items.Add(ToCard(widget));
            }

            var active = widgets.Count(w => w.IsActive);
            WidgetCountText.Text = $"{widgets.Count} available · {active} live";
            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _items.Clear();
            WidgetCountText.Text = "Core offline";
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "Willow Core is offline";
            StatusBar.Message = "Widgets could not be loaded. Reconnect and try again.";
            StatusBar.IsOpen = true;
        }
        finally
        {
            _loading = false;
        }
    }

    private static WidgetCardItem ToCard(GrpcCommon.WidgetInfo widget)
    {
        var description = widget.Config.TryGetValue("description", out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase)
                ? "Imported Rainmeter skin."
                : "Willow desktop widget.";

        return new WidgetCardItem
        {
            Id = widget.Id,
            Name = widget.Name,
            Description = description,
            TypeLabel = widget.Type.ToLowerInvariant() switch
            {
                "rainmeter" => "Rainmeter skin",
                "plugin" => "Widget plugin",
                _ => "Built-in widget"
            },
            Glyph = widget.Type.ToLowerInvariant() switch
            {
                "plugin" => "\uE8C0",
                _ => widget.Id.ToLowerInvariant() switch
                {
                    "clock" => "\uE823",
                    "system-monitor" => "\uE950",
                    "weather" => "\uE9CA",
                    _ => "\uE8A9"
                }
            },
            IsActive = widget.IsActive
        };
    }

    private async void OnToggleWidgetClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WidgetCardItem item)
        {
            return;
        }

        var monitor = (WidgetMonitorPicker.SelectedItem as MonitorOption)?.Index ?? 0;

        try
        {
            var result = item.IsActive
                ? await _client.UnloadWidgetAsync(item.Id)
                : await _client.LoadWidgetAsync(item.Id, monitor);

            ShowStatus(
                result.Success,
                result.Success ? (item.IsActive ? "Widget removed" : "Widget added") : "Could not update widget",
                result.Message);

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnImportSkinClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add("*");

            var window = ((App)Application.Current).MainWindowInstance;
            if (window != null)
            {
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            }

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null)
            {
                return;
            }

            var result = await _client.ImportRainmeterSkinAsync(folder.Path);
            ShowStatus(
                result.Success,
                result.Success ? "Rainmeter skin imported" : "Could not import skin",
                result.Message);

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not import the skin", ex.Message);
        }
    }

    private void ShowStatus(bool success, string title, string message)
    {
        StatusBar.Severity = success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
