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

        AddBackground();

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

    private void AddBackground()
    {
        var width = _skin.RecommendedWidth;
        var height = _skin.RecommendedHeight;
        switch (_skin.BackgroundMode)
        {
            case 2:
                AddSolidBackground(width, height);
                break;
            case 0:
            case 3:
            case 4:
                AddImageBackground(width, height, _skin.BackgroundMode);
                break;
        }
    }

    private void AddSolidBackground(double width, double height)
    {
        // Rainmeter's default SolidColor for BackgroundMode=2 is D2D1::ColorF::Gray.
        var color = RainmeterSkin.ParseColor(_skin.BackgroundColor, MediaColor.FromArgb(255, 128, 128, 128));
        var second = string.IsNullOrWhiteSpace(_skin.BackgroundColor2)
            ? color
            : RainmeterSkin.ParseColor(_skin.BackgroundColor2, color);
        if (color.A == 0 && second.A == 0)
        {
            return;
        }

        System.Windows.Media.Brush fill;
        if (color == second)
        {
            fill = new SolidColorBrush(color);
        }
        else
        {
            // Rainmeter (GDI+ compatible) background gradient: SolidColor is at the
            // edge found by GradientAngle + 180, SolidColor2 at GradientAngle.
            var start = FindEdgePoint(_skin.BackgroundGradientAngle + 180, 0, 0, width, height);
            var end = FindEdgePoint(_skin.BackgroundGradientAngle, 0, 0, width, height);
            var gradient = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = start,
                EndPoint = end
            };
            gradient.GradientStops.Add(new GradientStop(color, 0));
            gradient.GradientStops.Add(new GradientStop(second, 1));
            fill = gradient;
        }

        var rectangle = new UiRectangle
        {
            Width = width,
            Height = height,
            Fill = fill,
            SnapsToDevicePixels = true
        };
        Canvas.SetLeft(rectangle, 0);
        Canvas.SetTop(rectangle, 0);
        Surface.Children.Add(rectangle);
    }

    private static System.Windows.Point FindEdgePoint(double angle, double left, double top, double right, double bottom)
    {
        var baseAngle = angle % 360.0;
        if (baseAngle < 0)
        {
            baseAngle += 360.0;
        }

        var radians = baseAngle * Math.PI / 180.0;
        var width = right - left;
        var height = bottom - top;
        var tangent = Math.Atan2(height, width);
        var quadrant = (int)(baseAngle / 90.0) % 4 + 1;
        var axisAngle = quadrant switch
        {
            1 => radians,
            2 => Math.PI - radians,
            3 => radians - Math.PI,
            _ => 2 * Math.PI - radians
        };
        var halfArea = Math.Sqrt(width * width + height * height) / 2.0;
        var cosAxis = Math.Cos(Math.Abs(axisAngle - tangent));
        return new System.Windows.Point(
            left + width / 2.0 + halfArea * cosAxis * Math.Cos(radians),
            top + height / 2.0 + halfArea * cosAxis * Math.Sin(radians));
    }

    private void AddImageBackground(double width, double height, int mode)
    {
        if (string.IsNullOrEmpty(_skin.BackgroundImagePath) || !File.Exists(_skin.BackgroundImagePath))
        {
            return;
        }

        try
        {
            var bitmap = LoadBitmap(_skin.BackgroundImagePath);
            switch (mode)
            {
                case 0:
                    // BackgroundMode=0: image is the whole skin size.
                    var image = new UiImage
                    {
                        Source = bitmap,
                        Width = width,
                        Height = height,
                        Stretch = Stretch.Fill,
                        SnapsToDevicePixels = true
                    };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    Canvas.SetLeft(image, 0);
                    Canvas.SetTop(image, 0);
                    Surface.Children.Add(image);
                    break;
                case 3:
                    AddNineSliceBackground(bitmap, width, height);
                    break;
                case 4:
                    AddTiledBackground(bitmap, width, height);
                    break;
            }
        }
        catch
        {
            // A missing or corrupt background image leaves the skin transparent.
        }
    }

    private void AddNineSliceBackground(BitmapImage bitmap, double width, double height)
    {
        var pixelWidth = Math.Max(1, bitmap.PixelWidth);
        var pixelHeight = Math.Max(1, bitmap.PixelHeight);
        var margins = _skin.BackgroundMargins;
        var left = Math.Clamp(margins.Left, 0, pixelWidth);
        var right = Math.Clamp(margins.Right, 0, pixelWidth - left);
        var top = Math.Clamp(margins.Top, 0, pixelHeight);
        var bottom = Math.Clamp(margins.Bottom, 0, pixelHeight - top);

        var destLeft = Math.Clamp(left, 0, width);
        var destRight = Math.Clamp(right, 0, width - destLeft);
        var destTop = Math.Clamp(top, 0, height);
        var destBottom = Math.Clamp(bottom, 0, height - destTop);

        double[] sourceX = { 0, left, pixelWidth - right, pixelWidth };
        double[] sourceY = { 0, top, pixelHeight - bottom, pixelHeight };
        double[] targetX = { 0, destLeft, width - destRight, width };
        double[] targetY = { 0, destTop, height - destBottom, height };

        for (var row = 0; row < 3; row++)
        {
            var sourceTop = (int)Math.Round(sourceY[row]);
            var sourceBottom = (int)Math.Round(sourceY[row + 1]);
            var targetTop = targetY[row];
            var targetBottom = targetY[row + 1];
            if (sourceBottom <= sourceTop || targetBottom <= targetTop)
            {
                continue;
            }

            for (var column = 0; column < 3; column++)
            {
                var sourceLeft = (int)Math.Round(sourceX[column]);
                var sourceRight = (int)Math.Round(sourceX[column + 1]);
                var targetLeft = targetX[column];
                var targetRight = targetX[column + 1];
                if (sourceRight <= sourceLeft || targetRight <= targetLeft)
                {
                    continue;
                }

                var source = new CroppedBitmap(
                    bitmap,
                    new Int32Rect(
                        sourceLeft,
                        sourceTop,
                        sourceRight - sourceLeft,
                        sourceBottom - sourceTop));
                var slice = new UiImage
                {
                    Source = source,
                    Width = targetRight - targetLeft,
                    Height = targetBottom - targetTop,
                    Stretch = Stretch.Fill,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(slice, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(slice, targetLeft);
                Canvas.SetTop(slice, targetTop);
                Surface.Children.Add(slice);
            }
        }
    }

    private void AddTiledBackground(BitmapImage bitmap, double width, double height)
    {
        var tileWidth = Math.Max(1, bitmap.PixelWidth);
        var tileHeight = Math.Max(1, bitmap.PixelHeight);
        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            ViewportUnits = BrushMappingMode.Absolute,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, tileWidth, tileHeight),
            Viewbox = new Rect(0, 0, tileWidth, tileHeight)
        };
        var rectangle = new UiRectangle
        {
            Width = width,
            Height = height,
            Fill = brush,
            SnapsToDevicePixels = true
        };
        Canvas.SetLeft(rectangle, 0);
        Canvas.SetTop(rectangle, 0);
        Surface.Children.Add(rectangle);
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
