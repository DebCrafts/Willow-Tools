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
    private bool _loading;

    public GalleryPage()
    {
        InitializeComponent();
        GalleryGrid.ItemsSource = _items;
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
            ApplyFilter();
            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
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
        var filtered = _all
            .Where(item => kind == "all" || item.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _items.Clear();
        foreach (var item in filtered)
        {
            _items.Add(ToCard(item));
        }

        CountText.Text = filtered.Count == 1 ? "1 item" : $"{filtered.Count} items";
        EmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static GalleryCardItem ToCard(GrpcCommon.GalleryItem item)
    {
        var accent = ParseColor(item.Accent, Color.FromArgb(255, 143, 203, 161));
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
            AccentBrush = new SolidColorBrush(accent),
            HeaderBrush = new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)),
            CardBorderBrush = new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)),
            InstalledVisibility = item.Installed ? Visibility.Visible : Visibility.Collapsed,
            ActionLabel = item.Installed ? "Installed" : isWidget ? "Import" : "Install",
            CanInstall = !item.Installed
        };
    }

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
            var result = await _client.InstallGalleryItemAsync(item.Id);
            ShowStatus(
                result.Success,
                result.Success ? "Added to your library" : "Could not install",
                result.Message);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
            button.IsEnabled = true;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void OnKindFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_all.Count > 0)
        {
            ApplyFilter();
        }
    }

    private void OnOpenLibraryClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }

    private void ShowStatus(bool success, string title, string message)
    {
        StatusBar.Severity = success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    private static Color ParseColor(string? text, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var value = text.Trim().TrimStart('#');
        if (value.Length == 6 &&
            byte.TryParse(value[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(value[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(value[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }

        return fallback;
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
