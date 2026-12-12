using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WillowTools.Grpc.Client;
using WillowTools.UI.WinUI.Pages;
using Windows.Graphics;
using Windows.UI;

namespace WillowTools.UI.WinUI;

public sealed partial class MainWindow : Window
{
    private readonly WillowClient _client;
    private bool _connecting;

    public MainWindow(WillowClient client)
    {
        _client = client;
        InitializeComponent();

        Title = "Willow Tools";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ConfigureBackdrop();
        ConfigureWindowBounds();
    }

    /// <summary>
    /// Connects to (and if necessary starts) Willow Core, then opens the
    /// requested dashboard section.
    /// </summary>
    public async Task ConnectAsync(string? startPage = null)
    {
        if (_connecting)
        {
            return;
        }

        _connecting = true;
        SetCoreState(null, "Connecting…");

        var connected = false;
        try
        {
            connected = await _client.EnsureCoreAsync(TimeSpan.FromSeconds(25));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        SetCoreState(connected, connected ? "Core connected" : "Core offline");
        ConnectingOverlay.Visibility = Visibility.Collapsed;
        CoreInfoBar.IsOpen = !connected;
        NavigateToPage(NormalizePage(startPage));
        _connecting = false;
    }

    /// <summary>
    /// Switches the dashboard between the dark forest skin and the daylight
    /// skin. Pages use theme-aware brushes, so no navigation is required.
    /// </summary>
    public void ApplyTheme(ElementTheme theme)
    {
        RootGrid.RequestedTheme = theme;

        try
        {
            var isLight = theme == ElementTheme.Light ||
                (theme == ElementTheme.Default && RootGrid.ActualTheme == ElementTheme.Light);
            var foreground = isLight
                ? Color.FromArgb(255, 27, 42, 32)
                : Color.FromArgb(255, 232, 242, 234);
            var muted = isLight
                ? Color.FromArgb(255, 83, 104, 91)
                : Color.FromArgb(255, 185, 203, 190);

            AppWindow.TitleBar.ButtonForegroundColor = foreground;
            AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = muted;
            AppWindow.TitleBar.ButtonBackgroundColor = Color.FromArgb(0, 0, 0, 0);
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Color.FromArgb(0, 0, 0, 0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not theme the title bar: {ex.Message}");
        }
    }

    /// <summary>
    /// Hides the dashboard while Willow samples the desktop for a taskbar
    /// tint, so the sampled pixels are wallpaper rather than this window.
    /// </summary>
    public void MinimizeForCapture()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Minimize();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not minimize for capture: {ex.Message}");
        }
    }

    /// <summary>Brings the dashboard back after a colour sample.</summary>
    public void RestoreFromCapture()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Restore();
            }

            Activate();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not restore after capture: {ex.Message}");
        }
    }

    /// <summary>
    /// Navigates the dashboard and keeps the navigation pane in sync.
    /// </summary>
    public void NavigateToPage(string tag)
    {
        tag = NormalizePage(tag);

        var navigationItems = NavView.MenuItems
            .Concat(NavView.FooterMenuItems)
            .OfType<NavigationViewItem>();

        foreach (var navItem in navigationItems)
        {
            if (string.Equals(navItem.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                if (!ReferenceEquals(NavView.SelectedItem, navItem))
                {
                    NavView.SelectedItem = navItem;
                }

                break;
            }
        }

        Navigate(tag);
    }

    private static string NormalizePage(string? tag)
    {
        return tag?.ToLowerInvariant() switch
        {
            "wallpapers" => "wallpapers",
            "gallery" => "gallery",
            "widgets" => "widgets",
            "taskbar" => "taskbar",
            "profiles" => "profiles",
            "settings" => "settings",
            _ => "home"
        };
    }

    private void Navigate(string tag)
    {
        var pageType = tag switch
        {
            "wallpapers" => typeof(WallpapersPage),
            "gallery" => typeof(GalleryPage),
            "widgets" => typeof(WidgetsPage),
            "taskbar" => typeof(TaskbarPage),
            "profiles" => typeof(ProfilesPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(HomePage)
        };

        if (ContentFrame.CurrentSourcePageType == pageType)
        {
            return;
        }

        try
        {
            ContentFrame.Navigate(pageType);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Navigation to {pageType.Name} failed: {ex}");
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag)
        {
            Navigate(tag);
        }
    }

    private async void OnReconnectClick(object sender, RoutedEventArgs e)
    {
        await ConnectAsync(ContentFrame.CurrentSourcePageType?.Name.Replace("Page", string.Empty));
    }

    private void SetCoreState(bool? connected, string label)
    {
        StatusText.Text = label;

        if (connected == true)
        {
            StatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 126, 217, 155));
            StatusPill.Background = new SolidColorBrush(Color.FromArgb(36, 126, 217, 155));
            StatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(60, 126, 217, 155));
        }
        else if (connected == false)
        {
            StatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 224, 138, 138));
            StatusPill.Background = new SolidColorBrush(Color.FromArgb(32, 224, 138, 138));
            StatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(56, 224, 138, 138));
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 217, 196, 121));
            StatusPill.Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
            StatusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255));
        }
    }

    private void ConfigureBackdrop()
    {
        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            }
            else if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Backdrop unavailable: {ex.Message}");
        }
    }

    private void ConfigureWindowBounds()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var width = Math.Min(1280, (int)(work.Width * 0.94));
            var height = Math.Min(840, (int)(work.Height * 0.92));

            AppWindow.MoveAndResize(new RectInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2,
                width,
                height));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not size the window: {ex.Message}");
        }
    }
}
