using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Common;
using WillowTools.Grpc.Client;
using Windows.UI;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class GalleryPage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly ObservableCollection<GalleryCardItem> _items = new();
    private readonly List<GrpcCommon.GalleryItem> _all = new();
    private readonly Dictionary<string, GalleryCardItem> _cardsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Ui.Debouncer _searchDebouncer;
    private static readonly object AccentBrushCacheSync = new();
    private static readonly Dictionary<string, AccentBrushes> AccentBrushCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _loading;

    public GalleryPage()
    {
        InitializeComponent();
        _searchDebouncer = new Ui.Debouncer(TimeSpan.FromMilliseconds(160));
        GalleryGrid.ItemsSource = _items;
        GalleryGrid.SizeChanged += OnGalleryGridSizeChanged;
        GalleryGrid.Loaded += OnGalleryGridLoaded;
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
            var gallery = await _client.GetGalleryAsync();
            _all.Clear();
            _all.AddRange(gallery);
            SyncCards();
            ApplyFilter();
            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _cardsById.Clear();
            _items.Clear();
            EmptyPanel.Visibility = Visibility.Visible;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "Willow Core is offline";
            StatusBar.Message = "The gallery could not be loaded. Reconnect and try again.";
            StatusBar.IsOpen = true;
            CountText.Text = "0 items";
        }
        finally
        {
            _loading = false;
        }
    }

    private void ApplyFilter()
    {
        var kind = (KindFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        var query = GallerySearchBox.Text?.Trim() ?? string.Empty;
        var filtered = _all
            .Where(item => kind == "all" || item.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
            .Where(item => string.IsNullOrWhiteSpace(query) ||
                           item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                           (item.Author?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                           (item.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var desired = new List<GalleryCardItem>(filtered.Count);
        foreach (var item in filtered)
        {
            if (!_cardsById.TryGetValue(item.Id, out var card))
            {
                card = ToCard(item);
                _cardsById[item.Id] = card;
            }

            desired.Add(card);
        }

        Ui.SyncItems(_items, desired);

        CountText.Text = filtered.Count == 1 ? "1 item" : $"{filtered.Count} items";
        EmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DispatcherQueue.TryEnqueue(UpdateCardMetrics);
    }

    private void SyncCards()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _all)
        {
            seen.Add(item.Id);
            _cardsById[item.Id] = ToCard(item);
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

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _searchDebouncer.Stop();
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateHeaderLayout();
    }

    private void UpdateHeaderLayout()
    {
        var narrow = ActualWidth < 900;
        var compact = ActualWidth < 620;

        CountText.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        OpenFolderButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        OpenFolderButton.Content = narrow ? "Open folder" : "Open wallpaper folder";
        OpenFolderButton.Padding = narrow ? new Thickness(12, 8, 12, 8) : new Thickness(14, 8, 14, 8);
        KindFilter.Width = compact ? 130 : narrow ? 150 : 180;
        GallerySearchBox.MinWidth = compact ? 130 : narrow ? 140 : 160;
        GalleryToolbar.ColumnSpacing = compact ? 8 : 12;
    }

    private void OnGalleryGridLoaded(object sender, RoutedEventArgs e)
    {
        UpdateCardMetrics();
    }

    private void OnGalleryGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCardMetrics();
    }

    private void UpdateCardMetrics()
    {
        Ui.FitCardColumns(GalleryGrid);
    }

    private static GalleryCardItem ToCard(GrpcCommon.GalleryItem item)
    {
        var brushes = GetAccentBrushes(item.Accent);
        var isWidget = item.Kind.Equals("widget", StringComparison.OrdinalIgnoreCase);
        return new GalleryCardItem
        {
            Id = item.Id,
            Name = item.Name,
            Author = string.IsNullOrWhiteSpace(item.Author) ? "Willow Studio" : item.Author,
            Description = item.Description,
            KindLabel = isWidget ? "WIDGET" : "WALLPAPER",
            TypeLabel = string.IsNullOrWhiteSpace(item.Type)
                ? item.Kind
                : item.Type.ToUpperInvariant() + " · " + item.Kind,
            Glyph = isWidget ? "\uE8A9" : "\uE91B",
            AccentBrush = brushes.Accent,
            HeaderBrush = brushes.Header,
            CardBorderBrush = brushes.Border,
            InstalledVisibility = item.Installed ? Visibility.Visible : Visibility.Collapsed,
            ActionLabel = item.Installed ? "Installed" : isWidget ? "Import" : "Install",
            CanInstall = !item.Installed
        };
    }

    private static AccentBrushes GetAccentBrushes(string? accentText)
    {
        var key = accentText ?? string.Empty;
        lock (AccentBrushCacheSync)
        {
            if (AccentBrushCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var accent = Ui.ParseColor(accentText, Color.FromArgb(255, 143, 203, 161));
        var brushes = new AccentBrushes(
            new SolidColorBrush(accent),
            new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)),
            new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)));

        lock (AccentBrushCacheSync)
        {
            if (AccentBrushCache.Count >= 64)
            {
                AccentBrushCache.Clear();
            }

            AccentBrushCache[key] = brushes;
        }

        return brushes;
    }

    private sealed record AccentBrushes(
        SolidColorBrush Accent,
        SolidColorBrush Header,
        SolidColorBrush Border);

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GalleryCardItem item)
        {
            return;
        }

        var button = (Button)sender;
        button.IsEnabled = false;

        try
        {
            await Ui.RunCoreAsync(
                StatusBar,
                "Could not install",
                () => _client.InstallGalleryItemAsync(item.Id),
                "Added to your library",
                null,
                RefreshAsync);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshButton.RunAsync(PageRoot, GalleryGrid, RefreshAsync);
    }

    private void OnKindFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_all.Count > 0)
        {
            ApplyFilter();
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_all.Count > 0)
        {
            _searchDebouncer.Start(ApplyFilter);
        }
    }

    private void OnOpenLibraryClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }
}

public sealed class GalleryCardItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string KindLabel { get; init; } = string.Empty;
    public string TypeLabel { get; init; } = string.Empty;
    public string Glyph { get; init; } = string.Empty;
    public SolidColorBrush AccentBrush { get; init; } = new(Microsoft.UI.Colors.White);
    public SolidColorBrush HeaderBrush { get; init; } = new(Microsoft.UI.Colors.Transparent);
    public SolidColorBrush CardBorderBrush { get; init; } = new(Microsoft.UI.Colors.Transparent);
    public Visibility InstalledVisibility { get; init; } = Visibility.Collapsed;
    public string ActionLabel { get; init; } = "Install";
    public bool CanInstall { get; init; } = true;
}
