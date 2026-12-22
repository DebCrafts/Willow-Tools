using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Grpc.Client;
using Windows.Storage.Pickers;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class WidgetsPage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly ObservableCollection<WidgetCardItem> _items = new();
    private readonly List<GrpcCommon.WidgetInfo> _allWidgets = new();
    private readonly List<WidgetModel> _models = new();
    private readonly Dictionary<string, WidgetCardItem> _cardsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Ui.Debouncer _searchDebouncer;
    private readonly Ui.SelectionController<WidgetCardItem> _selectionController;
    private bool _loading;

    public WidgetsPage()
    {
        InitializeComponent();
        _searchDebouncer = new Ui.Debouncer(TimeSpan.FromMilliseconds(160));
        WidgetItems.ItemsSource = _items;
        _selectionController = new Ui.SelectionController<WidgetCardItem>(
            _items,
            _selectedIds,
            SelectModeButton,
            DeleteSelectedButton,
            WidgetCountText,
            700,
            () =>
            {
                ApplyWidgetFilter();
                return Task.CompletedTask;
            },
            async selected =>
            {
                var names = string.Join("\n", selected.Take(5).Select(s => "• " + s.Name));
                if (selected.Count > 5)
                {
                    names += $"\n…and {selected.Count - 5} more";
                }

                if (!await Ui.ConfirmAsync(
                        this,
                        selected.Count == 1
                            ? "Delete 1 widget?"
                            : $"Delete {selected.Count} widgets?",
                        "These imported Rainmeter skins are removed from Willow and their copied skin files are deleted.\n\n" + names,
                        "Delete",
                        "Keep"))
                {
                    return false;
                }

                var deleted = 0;
                string? firstError = null;
                foreach (var item in selected)
                {
                    try
                    {
                        var result = await _client.DeleteWidgetAsync(item.Id);
                        if (result.Success)
                        {
                            deleted++;
                        }
                        else
                        {
                            firstError ??= result.Message;
                        }
                    }
                    catch (Exception ex)
                    {
                        firstError ??= ex.Message;
                        break;
                    }
                }

                var failed = selected.Count - deleted;
                Ui.ShowStatus(StatusBar,
                    failed == 0,
                    failed == 0 ? "Widgets deleted" : "Some widgets could not be deleted",
                    failed == 0
                        ? $"{deleted} widget{(deleted == 1 ? string.Empty : "s")} removed."
                        : $"{deleted} deleted · {failed} failed" +
                          (string.IsNullOrWhiteSpace(firstError) ? "." : $": {firstError}"));

                await RefreshAsync();
                return failed == 0;
            },
            () => ActualWidth);

        WidgetItems.SizeChanged += OnWidgetItemsSizeChanged;
        WidgetItems.Loaded += OnWidgetItemsLoaded;
        SizeChanged += OnPageSizeChanged;
        Unloaded += OnPageUnloaded;
        UpdateHeaderLayout();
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
            await WidgetMonitorPicker.LoadAsync(_client);
            var widgets = await _client.GetWidgetsAsync();

            _allWidgets.Clear();
            _allWidgets.AddRange(widgets);
            SyncCards();
            ApplyWidgetFilter();
            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _allWidgets.Clear();
            _models.Clear();
            _cardsById.Clear();
            _items.Clear();
            WidgetCountText.Text = "Core offline";
            EmptyPanel.Visibility = Visibility.Visible;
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

    private void ApplyWidgetFilter()
    {
        var query = WidgetSearchBox.Text?.Trim() ?? string.Empty;
        var filtered = _models
            .Where(model => string.IsNullOrWhiteSpace(query) ||
                            model.Info.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            model.Info.Type.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            model.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(model => model.Info.Type == "rainmeter" ? 1 : 0)
            .ThenBy(model => model.Info.Name)
            .ToList();

        var selecting = _selectionController.SelectionMode;
        var desired = new List<WidgetCardItem>(filtered.Count);
        var active = 0;
        foreach (var model in filtered)
        {
            if (model.Info.IsActive)
            {
                active++;
            }

            var card = model.Card;
            card.IsSelectionMode = selecting;
            card.IsSelected = _selectedIds.Contains(card.Id);
            desired.Add(card);
        }

        Ui.SyncItems(_items, desired);

        WidgetCountText.Text = $"{filtered.Count} available · {active} live";
        EmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DispatcherQueue.TryEnqueue(UpdateCardMetrics);

        if (selecting)
        {
            var deletable = filtered
                .Where(model => model.CanDelete)
                .Select(model => model.Info.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _selectionController.HandleFilterChange(deletable);
        }
    }

    private void SyncCards()
    {
        _models.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selecting = _selectionController.SelectionMode;
        foreach (var widget in _allWidgets)
        {
            seen.Add(widget.Id);
            var description = DescriptionFor(widget);
            var typeLower = widget.Type.ToLowerInvariant();
            var typeLabel = typeLower switch
            {
                "rainmeter" => "Rainmeter skin",
                "plugin" => "Widget plugin",
                _ => "Built-in widget"
            };
            var glyph = typeLower switch
            {
                "plugin" => "\uE8C0",
                _ => widget.Id.ToLowerInvariant() switch
                {
                    "clock" => "\uE823",
                    "system-monitor" => "\uE950",
                    "weather" => "\uE9CA",
                    _ => "\uE8A9"
                }
            };
            var canDelete = widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase);

            if (_cardsById.TryGetValue(widget.Id, out var card) &&
                card.Name == widget.Name &&
                card.Description == description &&
                card.TypeLabel == typeLabel &&
                card.Glyph == glyph &&
                card.CanDelete == canDelete)
            {
                card.IsActive = widget.IsActive;
                card.IsSelectionMode = selecting;
                card.IsSelected = _selectedIds.Contains(widget.Id);
            }
            else
            {
                card = new WidgetCardItem
                {
                    Id = widget.Id,
                    Name = widget.Name,
                    Description = description,
                    TypeLabel = typeLabel,
                    Glyph = glyph,
                    IsActive = widget.IsActive,
                    CanDelete = canDelete,
                    IsSelectionMode = selecting,
                    IsSelected = _selectedIds.Contains(widget.Id)
                };
                _cardsById[widget.Id] = card;
            }

            _models.Add(new WidgetModel(widget, card, description, canDelete));
        }

        if (_cardsById.Count > seen.Count)
        {
            List<string>? stale = null;
            foreach (var id in _cardsById.Keys)
            {
                if (!seen.Contains(id))
                {
                    (stale ??= new List<string>()).Add(id);
                }
            }

            if (stale != null)
            {
                foreach (var id in stale)
                {
                    _cardsById.Remove(id);
                }
            }
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _searchDebouncer.Stop();
    }

    private void OnWidgetSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_allWidgets.Count > 0)
        {
            _searchDebouncer.Start(ApplyWidgetFilter);
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateHeaderLayout();
    }

    private void UpdateHeaderLayout()
    {
        var selecting = _selectionController.SelectionMode;
        var width = ActualWidth;
        var compact = width < 820;
        var narrow = width < 620;

        AvailableWidgetsTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        WidgetCountText.Visibility = width < 400 ? Visibility.Collapsed : Visibility.Visible;
        WidgetMonitorPicker.Visibility = selecting || width < 680
            ? Visibility.Collapsed
            : Visibility.Visible;
        ImportSkinButton.Visibility = selecting ? Visibility.Collapsed : Visibility.Visible;
        DeleteSelectedButton.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.Visibility = selecting || narrow ? Visibility.Collapsed : Visibility.Visible;
        SelectModeButton.Content = selecting ? "Cancel" : "Select";
        ImportSkinButton.Content = compact ? "Import" : "Import Rainmeter skin";
        WidgetMonitorPicker.Width = compact ? 190 : 240;
        WidgetsHeader.ColumnSpacing = compact ? 10 : 16;
        WidgetFilterBar.ColumnSpacing = compact ? 8 : 10;

        var labelsReserve = AvailableWidgetsTitle.Visibility == Visibility.Visible ? 300 : 140;
        var contentWidth = Math.Max(0, width - 56);
        WidgetSearchBox.Width = Math.Clamp(contentWidth - labelsReserve, 140, 360);

        if (selecting)
        {
            _selectionController.UpdateSelectionUi();
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshButton.RunAsync(PageRoot, WidgetItems, RefreshAsync);
    }

    private void OnWidgetItemsLoaded(object sender, RoutedEventArgs e)
    {
        UpdateCardMetrics();
    }

    private void OnWidgetItemsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCardMetrics();
    }

    /// <summary>
    /// Sizes widget cells to fill the row so cards keep a consistent gutter
    /// instead of ending short of the right edge.
    /// </summary>
    private void UpdateCardMetrics()
    {
        Ui.FitCardColumns(WidgetItems, gutter: 8);
    }

    private static string DescriptionFor(GrpcCommon.WidgetInfo widget)
    {
        return widget.Config.TryGetValue("description", out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : widget.Type.Equals("rainmeter", StringComparison.OrdinalIgnoreCase)
                ? "Imported Rainmeter skin."
                : "Willow desktop widget.";
    }

    private sealed record WidgetModel(
        GrpcCommon.WidgetInfo Info,
        WidgetCardItem Card,
        string Description,
        bool CanDelete);

    private async void OnToggleWidgetClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WidgetCardItem item)
        {
            return;
        }

        var monitor = WidgetMonitorPicker.SelectedMonitorIndex;

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not update widget",
            () => item.IsActive
                ? _client.UnloadWidgetAsync(item.Id)
                : _client.LoadWidgetAsync(item.Id, monitor),
            item.IsActive ? "Widget removed" : "Widget added",
            null,
            RefreshAsync);
    }

    private async void OnDeleteWidgetClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WidgetCardItem item)
        {
            return;
        }

        if (!await Ui.ConfirmAsync(
                this,
                $"Delete “{item.Name}”?",
                "The imported Rainmeter skin is removed from Willow and its copied skin files are deleted.",
                "Delete",
                "Keep"))
        {
            return;
        }

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not delete widget",
            () => _client.DeleteWidgetAsync(item.Id),
            "Widget deleted",
            null,
            async () =>
            {
                _selectedIds.Remove(item.Id);
                item.IsSelected = false;
                await RefreshAsync();
            });
    }

    private void OnWidgetCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_selectionController.SelectionMode &&
            (sender as FrameworkElement)?.DataContext is WidgetCardItem item &&
            item.CanDelete)
        {
            _selectionController.ToggleSelection(item);
        }
    }

    private void OnSelectModeClick(object sender, RoutedEventArgs e)
    {
        _selectionController.ToggleSelectionMode();
        UpdateHeaderLayout();
    }

    private async void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
    {
        await _selectionController.DeleteSelectedAsync();
        UpdateHeaderLayout();
    }

    private async void OnImportSkinClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Import Rainmeter skin",
                Content = "Choose a downloaded .rmskin package or a skin .ini file, or import a skin folder from disk. Packages can contain several skins; each one is added to your widget library.",
                PrimaryButtonText = "Package or .ini",
                SecondaryButtonText = "Skin folder",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };

            var choice = await dialog.ShowAsync();
            string? path;
            if (choice == ContentDialogResult.Primary)
            {
                var file = await Ui.PickFileAsync(PickerLocationId.Downloads, ".rmskin", ".ini");
                path = file?.Path;
            }
            else if (choice == ContentDialogResult.Secondary)
            {
                var folder = await Ui.PickFolderAsync(PickerLocationId.DocumentsLibrary);
                path = folder?.Path;
            }
            else
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            await Ui.RunCoreAsync(
                StatusBar,
                "Could not import the skin",
                () => _client.ImportRainmeterSkinAsync(path),
                "Rainmeter skins imported",
                null,
                RefreshAsync);
        }
        catch (Exception ex)
        {
            Ui.ShowStatus(StatusBar, false, "Could not import the skin", ex.Message);
        }
    }
}
