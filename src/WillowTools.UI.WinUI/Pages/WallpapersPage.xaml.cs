using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using WinRT.Interop;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class WallpapersPage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly ObservableCollection<WallpaperCardItem> _items = new();
    private readonly List<GrpcCommon.WallpaperInfo> _all = new();
    private bool _loading;

    public WallpapersPage()
    {
        InitializeComponent();
        WallpaperGrid.ItemsSource = _items;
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
            var wallpapers = await _client.GetWallpapersAsync();

            var selectedMonitor = (MonitorPicker.SelectedItem as MonitorOption)?.Index ?? 0;
            var options = displays
                .OrderBy(d => d.Index)
                .Select(d => new MonitorOption(d.Index, Ui.MonitorLabel(d)))
                .ToList();

            MonitorPicker.ItemsSource = options;
            if (options.Count > 0)
            {
                MonitorPicker.SelectedIndex = Math.Clamp(selectedMonitor, 0, options.Count - 1);
            }

            _all.Clear();
            _all.AddRange(wallpapers);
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
            StatusBar.Message = "The wallpaper library could not be loaded. Reconnect and try again.";
            StatusBar.IsOpen = true;
            CountText.Text = "0 wallpapers";
        }
        finally
        {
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

        _items.Clear();
        foreach (var wallpaper in filtered)
        {
            _items.Add(ToCard(wallpaper));
        }

        CountText.Text = filtered.Count == 1 ? "1 wallpaper" : $"{filtered.Count} wallpapers";
        EmptyPanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static WallpaperCardItem ToCard(GrpcCommon.WallpaperInfo wallpaper)
    {
        var thumbnail = Ui.LoadThumbnail(wallpaper.ThumbnailPath);
        if (thumbnail == null && !wallpaper.Properties.ContainsKey("solid"))
        {
            thumbnail = Ui.LoadThumbnail(wallpaper.Path);
        }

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
            Thumbnail = thumbnail,
            TileBrush = Ui.CreateTileBrush(wallpaper),
            IsActive = wallpaper.IsActive
        };
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WallpaperCardItem item)
        {
            return;
        }

        var monitor = (MonitorPicker.SelectedItem as MonitorOption)?.Index ?? 0;
        try
        {
            var result = await _client.SetWallpaperAsync(item.Id, monitor);
            ShowStatus(result.Success, result.Success ? "Wallpaper applied" : "Could not apply wallpaper", result.Message);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WallpaperCardItem)
        {
            return;
        }

        var monitor = (MonitorPicker.SelectedItem as MonitorOption)?.Index ?? 0;
        try
        {
            var result = await _client.CloseWallpaperAsync(monitor);
            ShowStatus(result.Success, "Wallpaper restored", result.Message);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not reach Willow Core", ex.Message);
        }
    }

    private async void OnBrowseFilesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                ViewMode = PickerViewMode.Thumbnail
            };

            foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".mp4", ".webm", ".webm", ".wmv", ".mov" })
            {
                picker.FileTypeFilter.Add(extension);
            }
            picker.FileTypeFilter.Add(".webs");

            var window = ((App)Application.Current).MainWindowInstance;
            if (window != null)
            {
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            }

            var files = await picker.PickMultipleFilesAsync();
            if (files == null || files.Count == 0)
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
                while (File.Exists(target))
                {
                    target = Path.Combine(AppPaths.WallpaperLibrary, $"{name} ({counter++}){extension}");
                }

                File.Copy(source, target);
                copied++;
            }

            ShowStatus(true, "Library updated", $"{copied} file{(copied == 1 ? string.Empty : "s")} added to your wallpaper library.");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(false, "Could not add wallpapers", ex.Message);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void OnTypeFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_all.Count > 0)
        {
            ApplyFilter();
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
