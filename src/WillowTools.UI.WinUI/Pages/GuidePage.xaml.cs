using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WillowTools.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class GuidePage : Page
{
    public GuidePage()
    {
        InitializeComponent();

        SizeChanged += (_, _) => UpdateResponsiveLayout();
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        var narrow = ActualWidth < 660;

        GuideStepsGrid.ColumnSpacing = narrow ? 0 : 18;
        GuideStepsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        GuideStepsGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        GuideStepsGrid.ColumnDefinitions[2].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Grid.SetRow(GuideStep1, 0);
        Grid.SetColumn(GuideStep1, 0);
        Grid.SetRow(GuideStep2, narrow ? 1 : 0);
        Grid.SetColumn(GuideStep2, narrow ? 0 : 1);
        Grid.SetRow(GuideStep3, narrow ? 2 : 0);
        Grid.SetColumn(GuideStep3, narrow ? 0 : 2);

        StackPair(GuideMainGrid, GuideColourCard, narrow, 3, 2);
        StackPair(GuideWidgetsGrid, GuideTaskbarCard, narrow, 1, 1);
        StackPair(GuideProfilesGrid, GuideSettingsCard, narrow, 1, 1);

        GuideTroubleshootGrid.ColumnSpacing = narrow ? 0 : 12;
        GuideTroubleshootGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        GuideTroubleshootGrid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Grid.SetRow(GuideTrouble1, 0);
        Grid.SetColumn(GuideTrouble1, 0);
        Grid.SetRow(GuideTrouble2, narrow ? 1 : 0);
        Grid.SetColumn(GuideTrouble2, narrow ? 0 : 1);
        Grid.SetRow(GuideTrouble3, narrow ? 2 : 1);
        Grid.SetColumn(GuideTrouble3, 0);
        Grid.SetRow(GuideTrouble4, narrow ? 3 : 1);
        Grid.SetColumn(GuideTrouble4, narrow ? 0 : 1);
    }

    private static void StackPair(Grid grid, FrameworkElement right, bool stacked, double leftWeight, double rightWeight)
    {
        grid.ColumnDefinitions[0].Width = new GridLength(leftWeight, GridUnitType.Star);
        grid.ColumnDefinitions[1].Width = stacked
            ? new GridLength(0)
            : new GridLength(rightWeight, GridUnitType.Star);
        grid.ColumnSpacing = stacked ? 0 : 14;

        Grid.SetRow(right, stacked ? 1 : 0);
        Grid.SetColumn(right, stacked ? 0 : 1);
    }

    private void OnOpenWallpapersClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.WallpaperLibrary);
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        Ui.OpenPath(AppPaths.Logs);
    }
}
