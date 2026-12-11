using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace WillowTools.Core.Widgets.Rainmeter;

public partial class RainmeterWidgetView : System.Windows.Controls.UserControl, IDisposable
{
    private readonly RainmeterSkin _skin;
    private readonly List<(RainmeterMeter Meter, TextBlock Block)> _blocks = new();
    private readonly DispatcherTimer _timer;

    public RainmeterWidgetView(string iniPath)
    {
        InitializeComponent();
        _skin = RainmeterSkin.Load(iniPath);

        foreach (var meter in _skin.Meters)
        {
            var block = new TextBlock
            {
                Text = meter.ResolveText(),
                FontFamily = new System.Windows.Media.FontFamily(string.IsNullOrWhiteSpace(meter.FontFace) ? "Segoe UI" : meter.FontFace),
                FontSize = Math.Max(6, meter.FontSize * 96.0 / 72.0),
                FontWeight = meter.Bold ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(RainmeterSkin.ParseColor(meter.FontColor, Colors.White)),
                TextWrapping = TextWrapping.NoWrap
            };

            if (!string.IsNullOrEmpty(meter.SolidColor))
            {
                block.Background = new SolidColorBrush(RainmeterSkin.ParseColor(meter.SolidColor, Colors.Transparent));
            }

            var align = meter.StringAlign.ToUpperInvariant();
            if (align.Contains("CENTER") || align.Contains("RIGHT"))
            {
                block.Width = meter.Width > 0 ? meter.Width : _skin.RecommendedWidth - 8;
                block.TextAlignment = align.Contains("CENTER") ? TextAlignment.Center : TextAlignment.Right;
            }

            Canvas.SetLeft(block, meter.X);
            Canvas.SetTop(block, meter.Y);
            Surface.Children.Add(block);
            _blocks.Add((meter, block));
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    private void Refresh()
    {
        foreach (var (meter, block) in _blocks)
        {
            if (!meter.IsDynamic)
            {
                continue;
            }

            block.Text = meter.ResolveText();
        }
    }

    public void Dispose()
    {
        _timer.Stop();
    }
}
