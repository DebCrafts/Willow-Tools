using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Common;
using WillowTools.Grpc.Client;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class WallpapersPage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly ObservableCollection<WallpaperCardItem> _items = new();
    private readonly List<GrpcCommon.WallpaperInfo> _all = new();
    private readonly Dictionary<string, WallpaperCardItem> _cardsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Ui.Debouncer _adjustmentDebouncer;
    private readonly Ui.Debouncer _searchDebouncer;
    private readonly Ui.SelectionController<WallpaperCardItem> _selectionController;
    private WallpaperCardItem? _selectedItem;
    private FrameworkElement? _selectedCard;
    private MediaPlayer? _cardPlayer;
    private MediaPlayerElement? _cardPlayerElement;
    private FrameworkElement? _previewCard;
    private ImageSource? _cardOriginalSource;
    private WebView2? _webPreview;
    private FrameworkElement? _webPreviewCard;
    private bool _webPreviewReady;
    private string? _webPreviewUrl;
    private bool _loading;
    private bool _updatingPanel;
    private bool _pushingAdjustments;
    private bool _pendingAdjustmentPush;

    public WallpapersPage()
    {
        InitializeComponent();
        WallpaperGrid.ItemsSource = _items;

        ZoomSlider.Maximum = 200;
        ZoomSlider.Minimum = 100;
        SpeedSlider.Maximum = 200;
        SpeedSlider.Minimum = 50;
        VolumeSlider.Maximum = 100;
        VolumeSlider.Minimum = 0;

        _adjustmentDebouncer = new Ui.Debouncer(TimeSpan.FromMilliseconds(240));
        _searchDebouncer = new Ui.Debouncer(TimeSpan.FromMilliseconds(160));

        _selectionController = new Ui.SelectionController<WallpaperCardItem>(
            _items,
            _selectedIds,
            SelectModeButton,
            DeleteSelectedButton,
            CountText,
            740,
            () =>
            {
                CloseSettings();
                ApplyFilter();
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
                            ? "Delete 1 wallpaper?"
                            : $"Delete {selected.Count} wallpapers?",
                        "These files are removed from your library. Wallpapers on the desktop are stopped and your Windows wallpaper restored where needed.\n\n" + names,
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
                        var result = await _client.DeleteWallpaperAsync(item.Id);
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
                    failed == 0 ? "Wallpapers deleted" : "Some wallpapers could not be deleted",
                    failed == 0
                        ? $"{deleted} wallpaper{(deleted == 1 ? string.Empty : "s")} removed."
                        : $"{deleted} deleted · {failed} failed" +
                          (string.IsNullOrWhiteSpace(firstError) ? "." : $": {firstError}"));

                await RefreshAsync();
                return failed == 0;
            },
            () => ActualWidth);

        Unloaded += OnPageUnloaded;
        SizeChanged += OnPageSizeChanged;
        WallpaperGrid.SizeChanged += OnWallpaperGridSizeChanged;

        // Cache layout state to avoid redundant work on every resize frame
        _lastHeaderWidth = 0;
        _lastSettingsWidth = 0;

        UpdateHeaderLayout();
    }

    // Cache layout state to avoid redundant work on every resize frame
    private double _lastHeaderWidth;
    private double _lastSettingsWidth;

    private int SelectedMonitorIndex => MonitorPicker.SelectedMonitorIndex;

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
        var selectedId = _selectedItem?.Id;
        var selectedState = _selectedItem != null ? SnapshotState(_selectedItem.Adjustments) : null;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        try
        {
            await MonitorPicker.LoadAsync(_client);
            var wallpapers = await _client.GetWallpapersAsync();

            _all.Clear();
            _all.AddRange(wallpapers);
            SyncCards();
            ApplyFilter();

            if (selectedId != null)
            {
                var refreshed = _items.FirstOrDefault(item =>
                    item.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
                if (refreshed != null)
                {
                    if (selectedState != null)
                    {
                        CopyState(selectedState, refreshed.Adjustments);
                    }

                    _selectedItem = refreshed;
                    _selectedCard = null;
                    ApplyStateToPanel(refreshed.Adjustments);
                    UpdateSelectedPanel();
                    QueueSelectionOutline();
                }
                else
                {
                    CloseSettings();
                }
            }

            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            StopCardPreview();
            CloseSettings();
            _cardsById.Clear();
            _items.Clear();
            EmptyPanel.Visibility = Visibility.Visible;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "Willow Core is offline";
            StatusBar.Message = "The wallpaper library could not be loaded. Reconnect and try again.";
            StatusBar.IsOpen = true;
            CountText.Text = "0 wallpapers";
        }
        finally
        {
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            _loading = false;
        }
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var filter = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

        var filtered = _all
            .Where(w => string.IsNullOrWhiteSpace(query) ||
                        w.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Where(w => filter switch
            {
                "image" => w.Type == GrpcCommon.WallpaperType.Image &&
                           !w.Properties.ContainsKey("solid"),
                "video" => w.Type == GrpcCommon.WallpaperType.Video,
                "gif" => w.Type == GrpcCommon.WallpaperType.Gif,
                "web" => w.Type == GrpcCommon.WallpaperType.Web,
                "solid" => w.Properties.ContainsKey("solid"),
                _ => true
            })
            .OrderByDescending(w => w.IsActive)
            .ThenBy(w => w.Properties.ContainsKey("solid"))
            .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var selecting = _selectionController.SelectionMode;
        var desired = new List<WallpaperCardItem>(filtered.Count);
        foreach (var wallpaper in filtered)
        {
            if (!_cardsById.TryGetValue(wallpaper.Id, out var card))
            {
                card = CreateCard(wallpaper);
                _cardsById[wallpaper.Id] = card;
            }

            card.IsSelectionMode = selecting;
            card.IsSelected = _selectedIds.Contains(wallpaper.Id);
            desired.Add(card);
        }

        Ui.SyncItems(_items, desired);

        CountText.Text = filtered.Count == 1 ? "1 wallpaper" : $"{filtered.Count} wallpapers";
        EmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DispatcherQueue.TryEnqueue(UpdateCardMetrics);

        if (selecting)
        {
            var deletable = filtered
                .Where(w => !w.Properties.ContainsKey("solid"))
                .Select(w => w.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _selectionController.HandleFilterChange(deletable);
        }

        if (_selectedItem != null &&
            !_items.Any(item => item.Id.Equals(_selectedItem.Id, StringComparison.OrdinalIgnoreCase)))
        {
            CloseSettings();
        }
        else if (_selectedItem != null)
        {
            QueueSelectionOutline();
        }
    }

    /// <summary>
    /// Updates the cached cards for the latest library snapshot. Cards keep
    /// their identity across refreshes and filters; only data-backed properties
    /// are refreshed here.
    /// </summary>
    private void SyncCards()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wallpaper in _all)
        {
            seen.Add(wallpaper.Id);
            if (_cardsById.TryGetValue(wallpaper.Id, out var existing))
            {
                UpdateCard(existing, wallpaper);
            }
            else
            {
                _cardsById[wallpaper.Id] = CreateCard(wallpaper);
            }
        }

        if (_cardsById.Count <= seen.Count)
        {
            return;
        }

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

    private WallpaperCardItem CreateCard(GrpcCommon.WallpaperInfo wallpaper)
    {
        var isSolid = wallpaper.Properties.ContainsKey("solid");
        var typeLabel = Ui.WallpaperTypeLabel(wallpaper.Type);
        if (wallpaper.Properties.TryGetValue("solid", out var hex))
        {
            typeLabel = $"Solid colour · {hex}";
        }

        return new WallpaperCardItem
        {
            Id = wallpaper.Id,
            Name = wallpaper.Name,
            TypeLabel = typeLabel,
            Glyph = Ui.WallpaperGlyph(wallpaper.Type),
            WallpaperType = wallpaper.Type,
            SourcePath = wallpaper.Path,
            ThumbnailPath = string.IsNullOrWhiteSpace(wallpaper.ThumbnailPath)
                ? null
                : wallpaper.ThumbnailPath,
            WebUrl = ResolveWebUrl(wallpaper),
            MonitorIndex = wallpaper.MonitorIndex,
            IsSolid = isSolid,
            CanDelete = !isSolid,
            IsSelectionMode = _selectionController.SelectionMode,
            IsSelected = _selectedIds.Contains(wallpaper.Id),
            Thumbnail = ResolveThumbnail(wallpaper, isSolid),
            TileBrush = Ui.CreateTileBrush(wallpaper),
            IsActive = wallpaper.IsActive,
            Adjustments = WallpaperAdjustmentState.From(wallpaper.Properties)
        };
    }

    private void UpdateCard(WallpaperCardItem card, GrpcCommon.WallpaperInfo wallpaper)
    {
        var isSolid = wallpaper.Properties.ContainsKey("solid");
        card.Thumbnail = ResolveThumbnail(wallpaper, isSolid);
        card.ThumbnailPath = string.IsNullOrWhiteSpace(wallpaper.ThumbnailPath)
            ? null
            : wallpaper.ThumbnailPath;
        card.WebUrl = ResolveWebUrl(wallpaper);
        card.IsActive = wallpaper.IsActive;
        card.MonitorIndex = wallpaper.MonitorIndex;
        CopyState(WallpaperAdjustmentState.From(wallpaper.Properties), card.Adjustments);
        card.IsSelectionMode = _selectionController.SelectionMode;
        card.IsSelected = _selectedIds.Contains(wallpaper.Id);
    }

    private static ImageSource? ResolveThumbnail(GrpcCommon.WallpaperInfo wallpaper, bool isSolid)
    {
        var thumbnail = Ui.LoadThumbnail(wallpaper.ThumbnailPath);
        if (thumbnail == null &&
            !isSolid &&
            wallpaper.Type is GrpcCommon.WallpaperType.Image or GrpcCommon.WallpaperType.Gif)
        {
            thumbnail = Ui.LoadThumbnail(wallpaper.Path);
        }

        return thumbnail;
    }

    private static string? ResolveWebUrl(GrpcCommon.WallpaperInfo wallpaper)
    {
        return wallpaper.Type == GrpcCommon.WallpaperType.Web &&
               wallpaper.Properties.TryGetValue("url", out var url) &&
               !string.IsNullOrWhiteSpace(url)
            ? url
            : null;
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement card)
        {
            return;
        }

        if (card.RenderTransform is ScaleTransform scale)
        {
            scale.ScaleX = 1.02;
            scale.ScaleY = 1.02;
        }

        if (FindDescendantByName(card, "HoverHint") is { } hint)
        {
            hint.Opacity = 1;
        }

        if (card.DataContext is WallpaperCardItem item)
        {
            StartCardPreview(card, item);
        }
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement card)
        {
            return;
        }

        // PointerExited bubbles when the pointer moves onto a child within the
        // card. Only tear the preview down once it is actually outside.
        var position = e.GetCurrentPoint(card).Position;
        if (position.X >= 0 && position.X < card.ActualWidth &&
            position.Y >= 0 && position.Y < card.ActualHeight)
        {
            return;
        }

        if (card.RenderTransform is ScaleTransform scale)
        {
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }

        if (FindDescendantByName(card, "HoverHint") is { } hint)
        {
            hint.Opacity = 0;
        }

        if (ReferenceEquals(_previewCard, card))
        {
            StopCardPreview();
        }
    }

    /// <summary>
    /// Plays video or animated GIFs inside the hovered card. Web wallpapers
    /// keep their cached frame; their live browser surface belongs to the
    /// desktop compositor in Core.
    /// </summary>
    private void StartCardPreview(FrameworkElement card, WallpaperCardItem item)
    {
        if (ReferenceEquals(_previewCard, card))
        {
            return;
        }

        StopCardPreview();

        var element = FindDescendantByName(card, "CardVideo") as MediaPlayerElement;
        var image = FindDescendantByName(card, "CardImage") as Image;
        if (element == null || image == null)
        {
            return;
        }

        _previewCard = card;

        if (item.IsVideo && File.Exists(item.SourcePath))
        {
            try
            {
                var player = new MediaPlayer
                {
                    IsLoopingEnabled = true,
                    IsMuted = true,
                    AutoPlay = true
                };
                player.Source = MediaSource.CreateFromUri(new Uri(item.SourcePath, UriKind.Absolute));
                element.SetMediaPlayer(player);
                element.Visibility = Visibility.Visible;
                player.Play();

                _cardPlayer = player;
                _cardPlayerElement = element;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not start the video preview: {ex.Message}");
                StopCardPreview();
            }

            return;
        }

        if (item.IsGif && File.Exists(item.SourcePath))
        {
            try
            {
                _cardOriginalSource = image.Source;
                image.Source = new BitmapImage
                {
                    UriSource = new Uri(item.SourcePath, UriKind.Absolute)
                };
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not start the GIF preview: {ex.Message}");
                StopCardPreview();
            }

            return;
        }

        if (item.WallpaperType == GrpcCommon.WallpaperType.Web &&
            !string.IsNullOrWhiteSpace(item.WebUrl))
        {
            _ = StartWebPreviewAsync(card, item);
        }
    }

    /// <summary>
    /// Renders a web wallpaper live inside the hovered card with a reusable
    /// WebView2 surface. The page is sent to about:blank on exit so animated
    /// canvas wallpapers stop using the GPU while the card is idle.
    /// </summary>
    private async Task StartWebPreviewAsync(FrameworkElement card, WallpaperCardItem item)
    {
        if (FindDescendantByName(card, "PreviewMediaHost") is not Panel host ||
            NormalizeWebUrl(item.WebUrl) is not { } url)
        {
            return;
        }

        try
        {
            if (_webPreview == null)
            {
                _webPreview = new WebView2
                {
                    IsHitTestVisible = false,
                    Opacity = 0
                };
                _webPreview.NavigationCompleted += OnWebPreviewNavigationCompleted;
            }

            _webPreviewCard = card;
            if (!ReferenceEquals(_webPreview.Parent, host))
            {
                if (_webPreview.Parent is Panel previous)
                {
                    previous.Children.Remove(_webPreview);
                }

                host.Children.Insert(Math.Min(1, host.Children.Count), _webPreview);
            }

            ApplyRoundedClip(_webPreview, host.ActualWidth, host.ActualHeight);

            // A reused controller only needs a fresh navigation; a cold one
            // initialises once and keeps the browser process warm.
            if (!_webPreviewReady)
            {
                await _webPreview.EnsureCoreWebView2Async();
                if (_webPreview.CoreWebView2 == null)
                {
                    return;
                }

                var core = _webPreview.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.IsMuted = true;
                _webPreviewReady = true;
            }

            if (!ReferenceEquals(_previewCard, _webPreviewCard) ||
                _webPreviewCard == null ||
                _webPreview.CoreWebView2 == null)
            {
                return;
            }

            _webPreview.Opacity = 0;
            if (!string.Equals(_webPreviewUrl, url, StringComparison.OrdinalIgnoreCase))
            {
                _webPreviewUrl = url;
                _webPreview.CoreWebView2.Navigate(url);
            }
            else
            {
                _webPreview.Opacity = 1;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not start the web preview: {ex.Message}");
            StopWebPreview();
        }
    }

    private void OnWebPreviewNavigationCompleted(
        WebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_webPreviewCard == null ||
            !ReferenceEquals(_previewCard, _webPreviewCard) ||
            !args.IsSuccess)
        {
            return;
        }

        _webPreview!.Opacity = 1;
    }

    private void StopCardPreview()
    {
        if (_cardPlayerElement != null)
        {
            _cardPlayerElement.SetMediaPlayer(null);
            _cardPlayerElement.Visibility = Visibility.Collapsed;
            _cardPlayerElement = null;
        }

        _cardPlayer?.Dispose();
        _cardPlayer = null;

        if (_previewCard != null && _cardOriginalSource != null &&
            FindDescendantByName(_previewCard, "CardImage") is Image image)
        {
            image.Source = _cardOriginalSource;
        }

        _cardOriginalSource = null;
        StopWebPreview();
        _previewCard = null;
    }

    private void StopWebPreview()
    {
        _webPreviewCard = null;
        _webPreviewUrl = null;

        if (_webPreview == null)
        {
            return;
        }

        _webPreview.Opacity = 0;
        if (_webPreview.Parent is Panel parent)
        {
            parent.Children.Remove(_webPreview);
        }

        try
        {
            _webPreview.CoreWebView2?.Navigate("about:blank");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not park the web preview: {ex.Message}");
        }
    }

    private static string? NormalizeWebUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var url = value.Trim();
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var fileUri)
                ? fileUri.AbsoluteUri
                : null;
        }

        if (!url.Contains("://", StringComparison.Ordinal))
        {
            url = "https://" + url;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.AbsoluteUri
            : null;
    }

    /// <summary>
    /// Rounds the WebView2 surface to match the card frame, since the native
    /// browser control does not honour the Border corner radius itself.
    /// </summary>
    private static void ApplyRoundedClip(UIElement element, double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(element);
        var geometry = visual.Compositor.CreateRoundedRectangleGeometry();
        geometry.Size = new System.Numerics.Vector2((float)width, (float)height);
        geometry.CornerRadius = new System.Numerics.Vector2(13, 13);
        visual.Clip = visual.Compositor.CreateGeometricClip(geometry);
    }

    private void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement card &&
            card.DataContext is WallpaperCardItem item)
        {
            if (_selectionController.SelectionMode)
            {
                if (item.CanDelete)
                {
                    _selectionController.ToggleSelection(item);
                }

                return;
            }

            SelectCard(card, item);
        }
    }

    private void SelectCard(FrameworkElement card, WallpaperCardItem item)
    {
        FlushPendingAdjustments();

        if (!ReferenceEquals(_selectedCard, card))
        {
            SetOutline(_selectedCard, false);
            _selectedCard = card;
        }

        SetOutline(card, true);
        _selectedItem = item;
        ApplyStateToPanel(item.Adjustments);
        SettingsPanel.Visibility = Visibility.Visible;
        SettingsScroll.ChangeView(null, 0, null, true);
        UpdateSelectedPanel();
        UpdateSettingsLayout();
    }

    private void OnScrimTapped(object sender, TappedRoutedEventArgs e)
    {
        CloseSettings();
    }

    private void OnSettingsViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        // When scrolling the settings panel (any method: wheel, scrollbar, touch),
        // release focus from any slider so its tooltip/value popup disappears
        // (fixes arrow-key glitch where value stays stuck)
        if (FocusManager.GetFocusedElement() is Slider)
        {
            FocusManager.TryMoveFocus(FocusNavigationDirection.Next);
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateHeaderLayout();
        UpdateSettingsLayout();
    }

    private void OnWallpaperGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCardMetrics();
    }

    private void UpdateCardMetrics()
    {
        Ui.FitCardColumns(WallpaperGrid);
    }

    /// <summary>
    /// Adapts the two-row gallery header to the page width: secondary actions
    /// and filters drop away as room runs out so the title and primary actions
    /// never feel cramped.
    /// </summary>
    private void UpdateHeaderLayout()
    {
        var selecting = _selectionController.SelectionMode;
        var width = ActualWidth;
        var narrow = width < 900;
        var compact = width < 720;

        // Skip if header layout hasn't meaningfully changed
        if (Math.Abs(width - _lastHeaderWidth) < 1 &&
            _lastHeaderNarrow == narrow &&
            _lastHeaderCompact == compact &&
            _lastHeaderSelecting == selecting)
        {
            return;
        }

        _lastHeaderWidth = width;
        _lastHeaderNarrow = narrow;
        _lastHeaderCompact = compact;
        _lastHeaderSelecting = selecting;

        OpenFolderButton.Visibility = selecting || narrow ? Visibility.Collapsed : Visibility.Visible;
        RefreshButton.Visibility = selecting || narrow ? Visibility.Collapsed : Visibility.Visible;
        MonitorPicker.Visibility = selecting || width < 660 ? Visibility.Collapsed : Visibility.Visible;
        AddWallpapersButton.Visibility = selecting ? Visibility.Collapsed : Visibility.Visible;
        DeleteSelectedButton.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        SelectModeButton.Content = selecting ? "Cancel" : "Select";
        TypeFilter.Visibility = selecting || compact ? Visibility.Collapsed : Visibility.Visible;
        AddWallpapersButton.Content = compact ? "Add" : "Add wallpapers";
        MonitorPicker.Width = compact ? 190 : 240;
        TypeFilter.Width = compact ? 130 : 150;
        WallpaperHeader.ColumnSpacing = compact ? 10 : 16;
        WallpaperFilterBar.ColumnSpacing = compact ? 8 : 10;

        var filterReserve = TypeFilter.Visibility == Visibility.Visible ? TypeFilter.Width + 10 : 0;
        var contentWidth = Math.Max(0, width - 56);
        SearchBox.Width = Math.Clamp(contentWidth - filterReserve - 120, 140, 360);

        if (selecting)
        {
            _selectionController.UpdateSelectionUi();
        }
    }

    // Cache header layout state
    private bool _lastHeaderNarrow;
    private bool _lastHeaderCompact;
    private bool _lastHeaderSelecting;

    /// <summary>
    /// Docks the adjustment panel beside the gallery when there is room and
    /// floats it over a dimmed gallery on narrower windows.
    /// </summary>
    private void UpdateSettingsLayout()
    {
        var isOpen = SettingsPanel.Visibility == Visibility.Visible;
        var overlay = isOpen && ActualWidth < 900;

        // Skip if settings layout hasn't changed
        if (Math.Abs(ActualWidth - _lastSettingsWidth) < 1 && _lastSettingsOverlay == overlay)
        {
            return;
        }

        _lastSettingsWidth = ActualWidth;
        _lastSettingsOverlay = overlay;

        SettingsPanel.Width = overlay
            ? Math.Max(288, Math.Min(360, ActualWidth - 80))
            : 340;
        SettingsPanel.HorizontalAlignment = overlay
            ? HorizontalAlignment.Right
            : HorizontalAlignment.Stretch;

        Grid.SetColumn(SettingsPanel, overlay ? 0 : 1);
        Grid.SetColumnSpan(SettingsPanel, overlay ? 2 : 1);

        Grid.SetColumn(SettingsScrim, 0);
        Grid.SetColumnSpan(SettingsScrim, 2);
        SettingsScrim.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
    }

    // Cache settings layout state
    private bool _lastSettingsOverlay;

    private void UpdateSelectedPanel()
    {
        if (_selectedItem == null)
        {
            return;
        }

        SettingsName.Text = _selectedItem.Name;
        SettingsType.Text = $"{_selectedItem.TypeLabel} · Display {SelectedMonitorIndex + 1}";

        var isAppliedHere = _selectedItem.IsActive && _selectedItem.MonitorIndex == SelectedMonitorIndex;
        RemoveSettingsButton.Visibility = isAppliedHere ? Visibility.Visible : Visibility.Collapsed;
        ApplySettingsButton.Content = isAppliedHere ? "Reapply to this display" : "Apply to this display";
        SpeedSection.Visibility = _selectedItem.IsVideo ? Visibility.Visible : Visibility.Collapsed;
        VolumeSection.Visibility = (_selectedItem.IsVideo || _selectedItem.WallpaperType == GrpcCommon.WallpaperType.Web) ? Visibility.Visible : Visibility.Collapsed;

        var canAdjust = _selectedItem.IsVideo ||
                        _selectedItem.IsGif ||
                        _selectedItem.WallpaperType == GrpcCommon.WallpaperType.Web;
        AdjustSection.Visibility = canAdjust ? Visibility.Visible : Visibility.Collapsed;
        AdjustUnavailable.Visibility = canAdjust ? Visibility.Collapsed : Visibility.Visible;

        SettingsPreviewFrame.Background = _selectedItem.TileBrush;
        ImageSource? preview = null;
        if (!_selectedItem.IsSolid)
        {
            preview = _selectedItem.IsGif
                ? Ui.LoadThumbnail(_selectedItem.SourcePath, 720)
                : Ui.LoadThumbnail(_selectedItem.ThumbnailPath, 720);
            preview ??= _selectedItem.IsVideo || _selectedItem.WallpaperType == GrpcCommon.WallpaperType.Web
                ? null
                : Ui.LoadThumbnail(_selectedItem.SourcePath, 720);
        }

        SettingsPreviewImage.Source = preview;
        SettingsPreviewGlyph.Visibility = preview == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyStateToPanel(WallpaperAdjustmentState state)
    {
        _updatingPanel = true;
        try
        {
            BrightnessSlider.Value = state.Brightness;
            ContrastSlider.Value = state.Contrast;
            SaturationSlider.Value = state.Saturation;
            HueSlider.Value = state.Hue;
            ZoomSlider.Value = state.Zoom;
            SpeedSlider.Value = state.Speed;
            VolumeSlider.Value = state.Volume;
            UpdateAdjustmentLabels();
            AdjustStatus.Text = state.IsDefault ? "Original look" : "Saved";
        }
        finally
        {
            _updatingPanel = false;
        }
    }

    private WallpaperAdjustmentState ReadPanel()
    {
        return new WallpaperAdjustmentState
        {
            Brightness = (int)Math.Round(BrightnessSlider.Value),
            Contrast = (int)Math.Round(ContrastSlider.Value),
            Saturation = (int)Math.Round(SaturationSlider.Value),
            Hue = (int)Math.Round(HueSlider.Value),
            Zoom = (int)Math.Round(ZoomSlider.Value),
            Speed = (int)Math.Round(SpeedSlider.Value),
            Volume = (int)Math.Round(VolumeSlider.Value)
        };
    }

    private static void CopyState(WallpaperAdjustmentState source, WallpaperAdjustmentState target)
    {
        target.Brightness = source.Brightness;
        target.Contrast = source.Contrast;
        target.Saturation = source.Saturation;
        target.Hue = source.Hue;
        target.Zoom = source.Zoom;
        target.Speed = source.Speed;
        target.Volume = source.Volume;
    }

    private static WallpaperAdjustmentState SnapshotState(WallpaperAdjustmentState source)
    {
        var copy = new WallpaperAdjustmentState();
        CopyState(source, copy);
        return copy;
    }

    private void UpdateAdjustmentLabels()
    {
        BrightnessValue.Text = FormatSigned((int)Math.Round(BrightnessSlider.Value));
        ContrastValue.Text = FormatSigned((int)Math.Round(ContrastSlider.Value));
        SaturationValue.Text = FormatSigned((int)Math.Round(SaturationSlider.Value));
        HueValue.Text = $"{FormatSigned((int)Math.Round(HueSlider.Value))}°";
        ZoomValue.Text = $"{Math.Round(ZoomSlider.Value):0}%";
        SpeedValue.Text = $"{SpeedSlider.Value / 100.0:0.00}×";
        VolumeValue.Text = $"{(int)Math.Round(VolumeSlider.Value)}%";
    }

    private static string FormatSigned(int value)
    {
        return value > 0 ? $"+{value}" : value.ToString();
    }

    private void OnAdjustmentChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateAdjustmentLabels();
        if (_updatingPanel || _selectedItem == null)
        {
            return;
        }

        CopyState(ReadPanel(), _selectedItem.Adjustments);
        AdjustStatus.Text = "Saving…";
        _adjustmentDebouncer.Start(() => _ = PushAdjustmentsAsync());
    }

    private async Task PushAdjustmentsAsync()
    {
        if (_selectedItem == null)
        {
            return;
        }

        if (_pushingAdjustments)
        {
            _pendingAdjustmentPush = true;
            return;
        }

        _pushingAdjustments = true;
        try
        {
            var state = ReadPanel();
            CopyState(state, _selectedItem.Adjustments);
            var result = await _client.UpdateWallpaperSettingsAsync(
                _selectedItem.Id,
                SelectedMonitorIndex,
                state.ToProperties());

            AdjustStatus.Text = result.Success ? "Saved" : "Could not save";
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            AdjustStatus.Text = "Core offline";
        }
        finally
        {
            _pushingAdjustments = false;
            if (_pendingAdjustmentPush)
            {
                _pendingAdjustmentPush = false;
                _adjustmentDebouncer.Start(() => _ = PushAdjustmentsAsync());
            }
        }
    }

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null ||
            (sender as FrameworkElement)?.Tag is not string preset)
        {
            return;
        }

        var state = ReadPanel();
        state.ApplyPreset(preset);
        ApplyStateToPanel(state);
        CopyState(state, _selectedItem.Adjustments);
        AdjustStatus.Text = "Saving…";
        _adjustmentDebouncer.Start(() => _ = PushAdjustmentsAsync());
    }

    private void OnResetAdjustmentsClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
        {
            return;
        }

        var state = new WallpaperAdjustmentState();
        ApplyStateToPanel(state);
        CopyState(state, _selectedItem.Adjustments);
        AdjustStatus.Text = "Saving…";
        _adjustmentDebouncer.Start(() => _ = PushAdjustmentsAsync());
    }

    private void OnCloseSettingsClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
    }

    private void CloseSettings()
    {
        FlushPendingAdjustments();
        SettingsPanel.Visibility = Visibility.Collapsed;
        SettingsScrim.Visibility = Visibility.Collapsed;
        _lastSettingsWidth = 0;
        SetOutline(_selectedCard, false);
        _selectedCard = null;
        _selectedItem = null;
    }

    /// <summary>
    /// Sends a pending debounced change before the panel switches to another
    /// wallpaper, so a quick click does not discard the last slider movement.
    /// </summary>
    private void FlushPendingAdjustments()
    {
        if (!_adjustmentDebouncer.IsRunning || _selectedItem == null)
        {
            return;
        }

        _adjustmentDebouncer.Flush();
    }

    private async Task PushCapturedAsync(
        WallpaperCardItem item,
        int monitorIndex,
        WallpaperAdjustmentState state)
    {
        try
        {
            await _client.UpdateWallpaperSettingsAsync(item.Id, monitorIndex, state.ToProperties());
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void SetOutline(FrameworkElement? card, bool visible)
    {
        if (card != null &&
            FindDescendantByName(card, "SelectedOutline") is { } outline)
        {
            outline.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Reconnects the selection outline after the grid rebuilds its cards.
    /// Containers are generated after layout, so this waits one dispatcher turn.
    /// </summary>
    private void QueueSelectionOutline()
    {
        if (_selectedItem == null)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_selectedItem == null)
            {
                return;
            }

            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_selectedItem == null ||
                    WallpaperGrid.ContainerFromItem(_selectedItem) is not GridViewItem container)
                {
                    return;
                }

                _selectedCard = FindDescendantByName(container, "CardRoot") as FrameworkElement;
                SetOutline(_selectedCard, true);
            });
        });
    }

    private void OnMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (_selectedItem != null)
        {
            UpdateSelectedPanel();
        }
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is WallpaperCardItem item)
        {
            await ApplyItemAsync(item);
        }
    }

    private async void OnApplySelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null)
        {
            await ApplyItemAsync(_selectedItem);
        }
    }

    private async Task ApplyItemAsync(WallpaperCardItem item)
    {
        var monitor = SelectedMonitorIndex;
        var state = ReferenceEquals(_selectedItem, item) ? ReadPanel() : item.Adjustments;
        CopyState(state, item.Adjustments);

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not apply wallpaper",
            () => _client.SetWallpaperAsync(item.Id, monitor, state.ToProperties()),
            "Wallpaper applied",
            null,
            RefreshAsync);
    }

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WallpaperCardItem item)
        {
            return;
        }

        await RemoveItemAsync(item.IsActive ? item.MonitorIndex : SelectedMonitorIndex);
    }

    private async void OnRemoveSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null)
        {
            await RemoveItemAsync(SelectedMonitorIndex);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WallpaperCardItem item)
        {
            return;
        }

        if (!await Ui.ConfirmAsync(
                this,
                $"Delete “{item.Name}”?",
                "The file is removed from your wallpaper library. If it is on the desktop, your Windows wallpaper is restored.",
                "Delete",
                "Keep"))
        {
            return;
        }

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not delete wallpaper",
            () => _client.DeleteWallpaperAsync(item.Id),
            "Wallpaper deleted",
            null,
            async () =>
            {
                _selectedIds.Remove(item.Id);
                item.IsSelected = false;
                await RefreshAsync();
            });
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

    private async Task RemoveItemAsync(int monitor)
    {
        await Ui.RunCoreAsync(
            StatusBar,
            "Could not reach Willow Core",
            () => _client.CloseWallpaperAsync(monitor),
            "Wallpaper restored",
            null,
            RefreshAsync);
    }

    private async void OnBrowseFilesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var files = await Ui.PickFilesAsync(
                PickerLocationId.PicturesLibrary,
                new[]
                {
                    ".jpg", ".jpeg", ".png", ".bmp", ".gif",
                    ".mp4", ".webm", ".wmv", ".mov", ".avi", ".mkv",
                    ".webs"
                },
                PickerViewMode.Thumbnail);

            if (files.Count == 0)
            {
                return;
            }

            Directory.CreateDirectory(AppPaths.WallpaperLibrary);
            var copied = 0;
            foreach (var file in files)
            {
                var source = file.Path;
                if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(source);
                var extension = Path.GetExtension(source);
                var target = Path.Combine(AppPaths.WallpaperLibrary, name + extension);
                var counter = 2;
                while (File.Exists(target) &&
                       !string.Equals(target, source, StringComparison.OrdinalIgnoreCase))
                {
                    target = Path.Combine(AppPaths.WallpaperLibrary, $"{name} ({counter++}){extension}");
                }

                if (!string.Equals(target, source, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(source, target);
                }

                copied++;
            }

            Ui.ShowStatus(StatusBar, true, "Library updated", $"{copied} file{(copied == 1 ? string.Empty : "s")} added to your wallpaper library.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Ui.ShowStatus(StatusBar, false, "Could not add wallpapers", ex.Message);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshButton.RunAsync(PageRoot, WallpaperGrid, RefreshAsync);
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_all.Count > 0)
        {
            _searchDebouncer.Start(ApplyFilter);
        }
    }

    private void OnTypeFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_all.Count > 0)
        {
            ApplyFilter();
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        StopCardPreview();
        _adjustmentDebouncer.Stop();
        _searchDebouncer.Stop();

        if (_webPreview != null)
        {
            _webPreview.NavigationCompleted -= OnWebPreviewNavigationCompleted;
            if (_webPreview.Parent is Panel parent)
            {
                parent.Children.Remove(_webPreview);
            }

            _webPreview.Close();
            _webPreview = null;
            _webPreviewReady = false;
        }
    }

    private static FrameworkElement? FindDescendantByName(DependencyObject root, string name)
    {
        if (root is FrameworkElement element &&
            string.Equals(element.Name, name, StringComparison.Ordinal))
        {
            return element;
        }

        var children = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < children; index++)
        {
            var match = FindDescendantByName(VisualTreeHelper.GetChild(root, index), name);
            if (match != null)
            {
                return match;
            }
        }

        return null;
    }
}
