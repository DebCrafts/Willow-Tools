using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WillowTools.Common;
using WillowTools.Grpc.Client;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class HomePage : Page
{
    private readonly WillowClient _client = ((App)Application.Current).Client;

    public HomePage()
    {
        InitializeComponent();

        SizeChanged += (_, _) => UpdateResponsiveLayout();
        UpdateResponsiveLayout();
    }

    // Cache layout state to avoid redundant work on every resize frame
    private bool _lastNarrow;
    private bool _lastStackedActions;

    private void UpdateResponsiveLayout()
    {
        var narrow = ActualWidth < 620;
        var stackedActions = ActualWidth < 520;

        if (narrow == _lastNarrow && stackedActions == _lastStackedActions)
        {
            return;
        }

        _lastNarrow = narrow;
        _lastStackedActions = stackedActions;

        StatsGrid.ColumnSpacing = narrow ? 0 : 14;
        StatsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        StatsGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        StatsGrid.ColumnDefinitions[2].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Grid.SetRow(WidgetsStat, narrow ? 1 : 0);
        Grid.SetColumn(WidgetsStat, narrow ? 0 : 1);
        Grid.SetRow(TaskbarStat, narrow ? 2 : 0);
        Grid.SetColumn(TaskbarStat, narrow ? 0 : 2);

        HomeColumnsGrid.ColumnSpacing = narrow ? 0 : 14;
        HomeColumnsGrid.ColumnDefinitions[0].Width = new GridLength(narrow ? 1 : 1.25, GridUnitType.Star);
        HomeColumnsGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Grid.SetRow(QuickActionsCard, narrow ? 1 : 0);
        Grid.SetColumn(QuickActionsCard, narrow ? 0 : 1);

        HeroActions.Orientation = stackedActions ? Orientation.Vertical : Orientation.Horizontal;
        foreach (var button in HeroActions.Children.OfType<Button>())
        {
            button.HorizontalAlignment = stackedActions ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        }
    }

    protected override async void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            // Run independent RPCs in parallel
            var displaysTask = _client.GetDisplaysAsync();
            var wallpapersTask = _client.GetWallpapersAsync();
            var widgetsTask = _client.GetWidgetsAsync();
            var taskbarTask = _client.GetTaskbarStateAsync();

            await Task.WhenAll(displaysTask, wallpapersTask, widgetsTask, taskbarTask);

            var displays = displaysTask.Result;
            var wallpapers = wallpapersTask.Result;
            var widgets = widgetsTask.Result;
            var taskbar = taskbarTask.Result;

            OfflineBar.IsOpen = false;

            var activeWallpapers = wallpapers
                .Where(w => w.IsActive)
                .GroupBy(w => w.MonitorIndex)
                .Select(g => g.First())
                .OrderBy(w => w.MonitorIndex)
                .ToList();

            var activeWidgets = widgets.Count(w => w.IsActive);

            ActiveWallpaperCount.Text = activeWallpapers.Count.ToString();
            ActiveWallpaperCaption.Text = activeWallpapers.Count == 0
                ? "Windows default wallpaper"
                : activeWallpapers.Count == 1
                    ? "Custom wallpaper on one display"
                    : $"Custom wallpapers on {activeWallpapers.Count} displays";

            ActiveWidgetCount.Text = activeWidgets.ToString();
            ActiveWidgetCaption.Text = activeWidgets == 0
                ? "No widgets on the desktop"
                : activeWidgets == 1
                    ? "One widget is running"
                    : $"{activeWidgets} widgets are running";

            TaskbarValue.Text = taskbar.IsVisible ? $"{taskbar.Opacity}%" : "Hidden";
            TaskbarCaption.Text = taskbar.IsVisible
                ? $"{Ui.FriendlyMode((WillowTools.Common.Services.TaskbarMode)(int)taskbar.Mode)}{(taskbar.AutoHide ? " · auto-hide" : string.Empty)}"
                : "Restore it from this dashboard";

            var hero = activeWallpapers.FirstOrDefault();
            if (hero != null)
            {
                HeroWallpaperName.Text = hero.Name;
                HeroWallpaperMeta.Text = $"{Ui.WallpaperTypeLabel(hero.Type)} · Display {hero.MonitorIndex + 1} · {displays.Count} display{(displays.Count == 1 ? string.Empty : "s")}";

                if (!hero.Properties.TryGetValue("solid", out var isSolid) ||
                    !isSolid.Equals("true", StringComparison.OrdinalIgnoreCase))
                {
                    HeroImage.Source = Ui.LoadThumbnail(hero.ThumbnailPath, 1280) ??
                                       Ui.LoadThumbnail(hero.Path, 1280);
                }
            }
            else
            {
                HeroWallpaperName.Text = displays.Count == 1
                    ? "Your desktop is ready"
                    : $"{displays.Count} displays, one quiet home";
                HeroWallpaperMeta.Text = "Choose a wallpaper from the gallery, then add a widget or two.";
            }

            WallpaperSummary.Text = activeWallpapers.Count == 0
                ? "Windows default wallpaper is active."
                : string.Join(
                    Environment.NewLine,
                    activeWallpapers.Select(w => $"Display {w.MonitorIndex + 1}: {w.Name} ({Ui.WallpaperTypeLabel(w.Type)})"));

            WidgetSummary.Text = activeWidgets == 0
                ? "No widgets yet — a clock is a nice first step."
                : $"{activeWidgets} widget{(activeWidgets == 1 ? string.Empty : "s")} live on the desktop.";

            TaskbarSummary.Text = taskbar.IsVisible
                ? $"{Ui.FriendlyMode((WillowTools.Common.Services.TaskbarMode)(int)taskbar.Mode)} · {taskbar.Opacity}% opacity{(taskbar.AutoHide ? " · auto-hide on" : string.Empty)}."
                : "Taskbar hidden. Use the Taskbar page to bring it back.";

            CoreSummary.Text = $"Connected · Willow Core on the named pipe · {wallpapers.Count} wallpapers available.";

            BuildMonitorList(displays, activeWallpapers);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            OfflineBar.IsOpen = true;
            HeroWallpaperName.Text = "Waiting for Willow Core";
            HeroWallpaperMeta.Text = "The desktop engine is not reachable right now.";
            WallpaperSummary.Text = "Core offline.";
            WidgetSummary.Text = "Core offline.";
            TaskbarSummary.Text = "Core offline.";
            CoreSummary.Text = "Core offline. Reconnect from the status pill above.";
            ActiveWallpaperCaption.Text = "Core offline";
            ActiveWidgetCaption.Text = "Core offline";
            TaskbarCaption.Text = "Core offline";
            MonitorList.Children.Clear();
        }
    }

    private void BuildMonitorList(
        IReadOnlyList<GrpcCommon.DisplayMonitor> displays,
        IReadOnlyList<GrpcCommon.WallpaperInfo> activeWallpapers)
    {
        MonitorList.Children.Clear();

        foreach (var display in displays.OrderBy(d => d.Index))
        {
            var active = activeWallpapers.FirstOrDefault(w => w.MonitorIndex == display.Index);

            var row = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(14, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255)),
                BorderThickness = new Thickness(1)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new StackPanel { Spacing = 2 };
            label.Children.Add(new TextBlock
            {
                Text = Ui.MonitorLabel(display),
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 232, 242, 234))
            });
            label.Children.Add(new TextBlock
            {
                Text = active == null ? "Windows default wallpaper" : $"{active.Name} · {Ui.WallpaperTypeLabel(active.Type)}",
                FontSize = 11,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 147, 169, 154)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var badge = new Border
            {
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(10),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(active == null
                    ? Windows.UI.Color.FromArgb(18, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(36, 143, 203, 161))
            };
            badge.Child = new TextBlock
            {
                Text = active == null ? "Native" : "Custom",
                FontSize = 10,
                Foreground = new SolidColorBrush(active == null
                    ? Windows.UI.Color.FromArgb(255, 185, 203, 190)
                    : Windows.UI.Color.FromArgb(255, 169, 221, 184))
            };

            Grid.SetColumn(badge, 1);
            grid.Children.Add(label);
            grid.Children.Add(badge);
            row.Child = grid;
            MonitorList.Children.Add(row);
        }

        if (displays.Count == 0)
        {
            MonitorList.Children.Add(new TextBlock
            {
                Text = "No displays detected.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 147, 169, 154))
            });
        }
    }

    private void OnBrowseWallpapersClick(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).MainWindowInstance?.NavigateToPage("wallpapers");
    }

    private void OnAddWidgetClick(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).MainWindowInstance?.NavigateToPage("widgets");
    }

    private void OnTaskbarClick(object sender, RoutedEventArgs e)
    {
        ((App)Application.Current).MainWindowInstance?.NavigateToPage("taskbar");
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.Logs);
    }
}
