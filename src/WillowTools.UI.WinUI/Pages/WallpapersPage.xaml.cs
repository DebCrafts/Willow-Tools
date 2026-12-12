using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Common;
using WillowTools.Grpc.Client;
using Windows.Media.Core;
using Windows.Media.Playback;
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
    private bool _previewOpen;
    private bool _scheduledPreviewRefresh;
    private int _previewRefreshAttempts;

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

        // Snapshots and video frames are rendered by Core in the background.
        // Refresh a few times so the cards upgrade from glyphs to real
        // previews without the user having to press refresh.
        if (!_scheduledPreviewRefresh &&
            filtered.Any(w => w.Type is GrpcCommon.WallpaperType.Web or GrpcCommon.WallpaperType.Video &&
                              string.IsNullOrWhiteSpace(w.ThumbnailPath)))
        {
            _scheduledPreviewRefresh = true;
            _ = RefreshPreviewsAsync();
        }
    }

    private async Task RefreshPreviewsAsync()
    {
        try
        {
            while (IsLoaded &&
                   _previewRefreshAttempts < 8 &&
                   _all.Any(w => w.Type is GrpcCommon.WallpaperType.Web or GrpcCommon.WallpaperType.Video &&
                                 string.IsNullOrWhiteSpace(w.ThumbnailPath)))
            {
                await Task.Delay(_previewRefreshAttempts == 0 ? 3500 : 5000);
                if (!IsLoaded)
                {
                    return;
                }

                _previewRefreshAttempts++;
                await RefreshAsync();
            }
        }
        finally
        {
            _scheduledPreviewRefresh = false;
        }
    }

    private static WallpaperCardItem ToCard(GrpcCommon.WallpaperInfo wallpaper)
    {
        var isSolid = wallpaper.Properties.ContainsKey("solid");
        var thumbnail = Ui.LoadThumbnail(wallpaper.ThumbnailPath);
        if (thumbnail == null &&
            !isSolid &&
            wallpaper.Type is GrpcCommon.WallpaperType.Image or GrpcCommon.WallpaperType.Gif)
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
            WallpaperType = wallpaper.Type,
            SourcePath = wallpaper.Path,
            ThumbnailPath = string.IsNullOrWhiteSpace(wallpaper.ThumbnailPath)
                ? null
                : wallpaper.ThumbnailPath,
            WebUrl = wallpaper.Type == GrpcCommon.WallpaperType.Web
                ? Ui.ReadWebUrl(wallpaper.Path)
                : null,
            IsSolid = isSolid,
            Thumbnail = thumbnail,
            TileBrush = Ui.CreateTileBrush(wallpaper),
            IsActive = wallpaper.IsActive
        };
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

        if (FindDescendantByName(card, "PreviewOverlay") is { } overlay)
        {
            overlay.Opacity = 1;
        }
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement card)
        {
            return;
        }

        if (card.RenderTransform is ScaleTransform scale)
        {
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }

        if (FindDescendantByName(card, "PreviewOverlay") is { } overlay)
        {
            overlay.Opacity = 0;
        }
    }

    private async void OnPreviewTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_previewOpen ||
            (sender as FrameworkElement)?.DataContext is not WallpaperCardItem item)
        {
            return;
        }

        var (content, player) = BuildPreview(item);
        if (content == null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = item.Name,
            Content = content,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            MaxWidth = 780
        };

        _previewOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _previewOpen = false;
            if (player?.MediaPlayer != null)
            {
                player.MediaPlayer.Pause();
            }
        }
    }

    private (FrameworkElement? Content, MediaPlayerElement? Player) BuildPreview(WallpaperCardItem item)
    {
        if (item.IsSolid)
        {
            return (new Border
            {
                Width = 700,
                Height = 394,
                CornerRadius = new CornerRadius(14),
                Background = item.TileBrush
            }, null);
        }

        if (item.WallpaperType == GrpcCommon.WallpaperType.Video &&
            File.Exists(item.SourcePath))
        {
            var player = new MediaPlayerElement
            {
                Width = 700,
                Height = 394,
                AutoPlay = true,
                AreTransportControlsEnabled = false,
                Stretch = Stretch.UniformToFill
            };

            var mediaPlayer = new MediaPlayer
            {
                IsLoopingEnabled = true,
                IsMuted = true,
                AutoPlay = true
            };
            mediaPlayer.Source = MediaSource.CreateFromUri(new Uri(item.SourcePath));
            player.SetMediaPlayer(mediaPlayer);
            return (player, player);
        }

        if (item.WallpaperType == GrpcCommon.WallpaperType.Web)
        {
            var panel = new StackPanel { Width = 700, Spacing = 8 };
            var snapshot = Ui.LoadThumbnail(item.ThumbnailPath, 960);
            if (snapshot != null)
            {
                panel.Children.Add(new Image
                {
                    Source = snapshot,
                    Width = 700,
                    Height = 394,
                    Stretch = Stretch.UniformToFill
                });
            }
            else
            {
                panel.Children.Add(new Border
                {
                    Width = 700,
                    Height = 394,
                    CornerRadius = new CornerRadius(14),
                    Background = item.TileBrush,
                    Child = new FontIcon
                    {
                        Glyph = item.Glyph,
                        FontSize = 42,
                        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 169, 198, 179)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }

            panel.Children.Add(new TextBlock
            {
                Text = "Cached first frame. The web wallpaper keeps animating live on your desktop.",
                Style = (Style)Application.Current.Resources["CaptionStyle"]
            });

            if (!string.IsNullOrWhiteSpace(item.WebUrl))
            {
                var open = new HyperlinkButton { Content = "Open web wallpaper source" };
                open.Click += (_, _) => OpenWebUrl(item.WebUrl);
                panel.Children.Add(open);
            }

            return (panel, null);
        }

        var source = item.WallpaperType == GrpcCommon.WallpaperType.Gif
            ? item.SourcePath
            : item.ThumbnailPath ?? item.SourcePath;
        var image = Ui.LoadThumbnail(source, 960) ?? Ui.LoadThumbnail(item.ThumbnailPath, 960);
        if (image != null)
        {
            return (new Image
            {
                Source = image,
                Width = 700,
                MaxHeight = 394,
                Stretch = Stretch.Uniform
            }, null);
        }

        return (new Border
        {
            Width = 700,
            Height = 394,
            CornerRadius = new CornerRadius(14),
            Background = item.TileBrush,
            Child = new FontIcon
            {
                Glyph = item.Glyph,
                FontSize = 42,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 169, 198, 179)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        }, null);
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

    private static void OpenWebUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            Ui.OpenPath(uri.LocalPath);
            return;
        }

        Ui.OpenUrl(url);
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
