using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WillowTools.WidgetSDK;

namespace WillowTools.SampleWidgetPlugin;

/// <summary>
/// A small example plugin. It shows how to build a WPF view, keep it live
/// with a dispatcher timer, and dispose resources when the widget closes.
/// </summary>
public sealed class OrbitWidgetPlugin : IWidgetPlugin
{
    public string Id => "orbit";

    public string Name => "Willow Orbit";

    public string Description => "A live greeting, clock and week-progress orbit in the Willow palette.";

    public string Author => "Willow Samples";

    public double DefaultWidth => 300;

    public double DefaultHeight => 190;

    public FrameworkElement CreateView(WidgetPluginContext context)
    {
        return new OrbitWidgetView(context);
    }
}

internal sealed class OrbitWidgetView : Grid, IDisposable
{
    private static readonly Brush BrightBrush = new SolidColorBrush(Color.FromRgb(240, 246, 241));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(142, 167, 149));
    private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(143, 203, 161));
    private static readonly Brush TrackBrush = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));

    private readonly TextBlock _glyph;
    private readonly TextBlock _time;
    private readonly TextBlock _greeting;
    private readonly TextBlock _weekLabel;
    private readonly Border _weekFill;
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public OrbitWidgetView(WidgetPluginContext context)
    {
        Margin = new Thickness(2, 0, 2, 0);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _glyph = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 13,
            Foreground = AccentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0)
        };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal
        };
        header.Children.Add(_glyph);
        header.Children.Add(new TextBlock
        {
            Text = "WILLOW ORBIT",
            FontFamily = new FontFamily("Segoe UI Variable Text"),
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = MutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(3),
            Background = AccentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        });
        Children.Add(header);

        _time = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Display"),
            FontSize = 46,
            FontWeight = FontWeights.SemiBold,
            Foreground = BrightBrush,
            Margin = new Thickness(-2, 10, 0, 0)
        };
        SetRow(_time, 1);
        Children.Add(_time);

        _greeting = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text"),
            FontSize = 12.5,
            Foreground = MutedBrush,
            Margin = new Thickness(1, 0, 0, 0)
        };
        SetRow(_greeting, 2);
        Children.Add(_greeting);

        var footer = new Grid { Margin = new Thickness(1, 12, 1, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dateBlock = new StackPanel();
        dateBlock.Children.Add(new TextBlock
        {
            Text = DateTime.Now.ToString("dddd", CultureInfo.CurrentCulture),
            FontFamily = new FontFamily("Segoe UI Variable Text"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentBrush,
            Margin = new Thickness(0, 0, 0, 2)
        });
        dateBlock.Children.Add(new TextBlock
        {
            Text = DateTime.Now.ToString("d MMMM", CultureInfo.CurrentCulture),
            FontFamily = new FontFamily("Segoe UI Variable Text"),
            FontSize = 10,
            Foreground = MutedBrush
        });
        footer.Children.Add(dateBlock);

        _weekLabel = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 9.5,
            Foreground = MutedBrush,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        SetColumn(_weekLabel, 1);
        footer.Children.Add(_weekLabel);
        SetRow(footer, 4);
        Children.Add(footer);

        var progress = new Grid { Height = 3, Margin = new Thickness(1, 10, 1, 0), VerticalAlignment = VerticalAlignment.Bottom };
        progress.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(2),
            Background = TrackBrush
        });
        _weekFill = new Border
        {
            CornerRadius = new CornerRadius(2),
            Background = new LinearGradientBrush(
                Color.FromRgb(78, 139, 99),
                Color.FromRgb(143, 203, 161),
                new Point(0, 0),
                new Point(1, 0)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };
        progress.Children.Add(_weekFill);
        progress.SizeChanged += (_, _) => UpdateWeekProgress();
        SetRow(progress, 3);
        Children.Add(progress);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Update();
        _timer.Start();
        Update();
    }

    private void Update()
    {
        if (_disposed)
        {
            return;
        }

        var now = DateTime.Now;
        _time.Text = now.ToString("HH:mm");
        _greeting.Text = now.Hour switch
        {
            < 5 => "Quiet hours. The desktop keeps watch.",
            < 12 => "Good morning. Start gently.",
            < 17 => "Good afternoon. Keep the momentum.",
            < 21 => "Good evening. Wind down well.",
            _ => "Late light. Let the day settle."
        };

        var dayOfYear = now.DayOfYear;
        var yearLength = DateTime.IsLeapYear(now.Year) ? 366 : 365;
        var progress = dayOfYear / (double)yearLength;
        _weekLabel.Text = $"DAY {dayOfYear:000} / {yearLength} · {progress:P0}";
        UpdateWeekProgress(progress);

        _glyph.Text = now.Hour switch
        {
            >= 6 and < 18 => "\uE706", // sun
            _ => "\uE708" // clear night
        };
    }

    private void UpdateWeekProgress()
    {
        var dayOfYear = DateTime.Now.DayOfYear;
        var yearLength = DateTime.IsLeapYear(DateTime.Now.Year) ? 366 : 365;
        UpdateWeekProgress(dayOfYear / (double)yearLength);
    }

    private void UpdateWeekProgress(double fraction)
    {
        var available = Math.Max(0, ActualWidth - 8);
        _weekFill.Width = Math.Clamp(available * fraction, 0, available);
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}
