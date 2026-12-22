using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MediaColor = System.Windows.Media.Color;
using UiImage = System.Windows.Controls.Image;
using UiRectangle = System.Windows.Shapes.Rectangle;

namespace WillowTools.Core.Widgets.Rainmeter;

public partial class RainmeterWidgetView : TimedWidgetView
{
    private readonly RainmeterSkin _skin;
    private readonly List<(RainmeterMeter Meter, TextBlock Block)> _textBlocks = new();

    public RainmeterWidgetView(string iniPath)
    {
        InitializeComponent();
        _skin = RainmeterSkin.Load(iniPath);
        Surface.Width = _skin.RecommendedWidth;
        Surface.Height = _skin.RecommendedHeight;

        foreach (var meter in _skin.Meters)
        {
            switch (meter.Kind)
            {
                case RainmeterMeterKind.String:
                    AddStringMeter(meter);
                    break;
                case RainmeterMeterKind.Image:
                    AddImageMeter(meter);
                    break;
                case RainmeterMeterKind.Shape:
                    AddShapeMeter(meter);
                    break;
            }
        }

        StartTimer(TimeSpan.FromSeconds(1), updateImmediately: false);
    }

    protected override Task UpdateAsync()
    {
        foreach (var (meter, block) in _textBlocks)
        {
            if (!meter.IsDynamic)
            {
                continue;
            }

            var text = meter.ResolveText();
            if (!string.Equals(block.Text, text, StringComparison.Ordinal))
            {
                block.Text = text;
            }
        }

        return Task.CompletedTask;
    }

    private void AddStringMeter(RainmeterMeter meter)
    {
        var block = new TextBlock
        {
            Text = meter.ResolveText(),
            FontFamily = RainmeterFontResolver.Resolve(meter.FontFace, _skin.FontsDirectory),
            FontSize = meter.FontSizeDip,
            FontWeight = FontWeight.FromOpenTypeWeight(Math.Clamp(meter.FontWeight, 1, 999)),
            FontStyle = meter.Italic ? FontStyles.Italic : FontStyles.Normal,
            Foreground = new SolidColorBrush(RainmeterSkin.ParseColor(meter.FontColor, Colors.White)),
            TextWrapping = TextWrapping.NoWrap,
            TextAlignment = meter.HasExplicitWidth ? meter.EffectiveTextAlignment : TextAlignment.Left,
            SnapsToDevicePixels = true
        };

        if (meter.HasExplicitWidth)
        {
            block.Width = meter.Width;
        }

        if (meter.HasExplicitHeight)
        {
            block.Height = meter.Height;
        }

        if (!string.IsNullOrWhiteSpace(meter.SolidColor))
        {
            var background = RainmeterSkin.ParseColor(meter.SolidColor, Colors.Transparent);
            if (background.A > 0)
            {
                block.Background = new SolidColorBrush(background);
            }
        }

        Canvas.SetLeft(block, meter.X);
        Canvas.SetTop(block, meter.Y);
        Surface.Children.Add(block);
        _textBlocks.Add((meter, block));
    }

    private void AddImageMeter(RainmeterMeter meter)
    {
        if (string.IsNullOrEmpty(meter.ImagePath) || !File.Exists(meter.ImagePath))
        {
            return;
        }

        try
        {
            var bitmap = LoadBitmap(meter.ImagePath);
            var width = Math.Max(1, meter.Width);
            var height = Math.Max(1, meter.Height);
            FrameworkElement element;

            var tint = string.IsNullOrWhiteSpace(meter.ImageTint)
                ? Colors.Transparent
                : RainmeterSkin.ParseColor(meter.ImageTint, Colors.Transparent);

            if (tint.A > 0)
            {
                element = new UiRectangle
                {
                    Width = width,
                    Height = height,
                    Fill = new SolidColorBrush(tint),
                    OpacityMask = new ImageBrush(bitmap) { Stretch = Stretch.Fill }
                };
            }
            else
            {
                var image = new UiImage
                {
                    Source = bitmap,
                    Width = width,
                    Height = height,
                    Stretch = Stretch.Uniform,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                element = image;
            }

            Canvas.SetLeft(element, meter.X);
            Canvas.SetTop(element, meter.Y);
            Surface.Children.Add(element);
        }
        catch
        {
            // A missing or corrupt image leaves the meter invisible.
        }
    }

    private void AddShapeMeter(RainmeterMeter meter)
    {
        foreach (var shape in meter.Shapes)
        {
            var fill = string.IsNullOrWhiteSpace(shape.FillColor)
                ? Colors.Transparent
                : RainmeterSkin.ParseColor(shape.FillColor, Colors.Transparent);
            var stroke = string.IsNullOrWhiteSpace(shape.StrokeColor)
                ? Colors.Transparent
                : RainmeterSkin.ParseColor(shape.StrokeColor, Colors.Transparent);
            var fillBrush = fill.A > 0 ? new SolidColorBrush(fill) : null;
            var strokeBrush = shape.StrokeWidth > 0 && stroke.A > 0 ? new SolidColorBrush(stroke) : null;

            if (shape.Kind == RainmeterShapeKind.Line ||
                (shape.Kind == RainmeterShapeKind.Rectangle &&
                 (Math.Abs(shape.Width) < 0.001 || Math.Abs(shape.Height) < 0.001)))
            {
                var x1 = meter.X + shape.X;
                var y1 = meter.Y + shape.Y;
                var line = new Line
                {
                    X1 = x1,
                    Y1 = y1,
                    X2 = x1 + shape.Width,
                    Y2 = y1 + shape.Height,
                    Stroke = strokeBrush ?? fillBrush ?? new SolidColorBrush(Colors.Black),
                    StrokeThickness = Math.Max(1, shape.StrokeWidth)
                };
                Surface.Children.Add(line);
                continue;
            }

            if (shape.Kind == RainmeterShapeKind.Ellipse)
            {
                var ellipse = new Ellipse
                {
                    Width = Math.Max(0.1, shape.Width),
                    Height = Math.Max(0.1, shape.Height),
                    Fill = fillBrush,
                    Stroke = strokeBrush,
                    StrokeThickness = shape.StrokeWidth
                };
                Canvas.SetLeft(ellipse, meter.X + shape.X);
                Canvas.SetTop(ellipse, meter.Y + shape.Y);
                Surface.Children.Add(ellipse);
                continue;
            }

            var rectangle = new UiRectangle
            {
                Width = Math.Max(0.1, shape.Width),
                Height = Math.Max(0.1, shape.Height),
                RadiusX = Math.Min(shape.RadiusX, shape.Width / 2),
                RadiusY = Math.Min(shape.RadiusY, shape.Height / 2),
                Fill = fillBrush,
                Stroke = strokeBrush,
                StrokeThickness = shape.StrokeWidth
            };
            Canvas.SetLeft(rectangle, meter.X + shape.X);
            Canvas.SetTop(rectangle, meter.Y + shape.Y);
            Surface.Children.Add(rectangle);
        }
    }

    private static BitmapImage LoadBitmap(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
