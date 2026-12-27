using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WillowTools.Core.Widgets.Engine;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Custom-drawn skin surface. Rendering is done directly from the engine's
/// computed meter state into a DrawingContext, which keeps the number of WPF
/// visual elements constant no matter how often a skin updates.
/// </summary>
internal sealed class SkinSurface : FrameworkElement
{
    private const double Epsilon = 0.0001;

    private readonly SkinWindow _window;
    private readonly Dictionary<MediaColor, SolidColorBrush> _brushes = new();
    private readonly Dictionary<string, TextRenderCache> _textCaches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapCacheEntry> _bitmaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BackgroundCacheEntry> _backgrounds = new(StringComparer.OrdinalIgnoreCase);

    private SkinRuntime? _runtime;

    public SkinSurface(SkinWindow window)
    {
        _window = window;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
    }

    public SkinRuntime? Runtime
    {
        get => _runtime;
        set
        {
            if (ReferenceEquals(_runtime, value))
            {
                return;
            }

            _runtime = value;
            _textCaches.Clear();
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var runtime = _runtime;
        if (runtime == null || runtime.IsDisposed)
        {
            return;
        }

        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0.01 || height <= 0.01)
        {
            return;
        }

        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        try
        {
            try
            {
                DrawBackground(drawingContext, runtime, width, height);
            }
            catch
            {
                // A broken background image must not prevent meters from drawing.
            }

            foreach (var meter in runtime.MeterOrder)
            {
                try
                {
                    DrawMeter(drawingContext, runtime, meter);
                }
                catch
                {
                    // Keep the rest of the skin alive if one meter is malformed.
                }
            }
        }
        finally
        {
            drawingContext.Pop();
        }
    }

    // ---- Background ----

    private void DrawBackground(DrawingContext dc, SkinRuntime runtime, double width, double height)
    {
        var options = runtime.Options;
        var surface = new Rect(0, 0, width, height);
        switch (options.BackgroundMode)
        {
            case 2:
                DrawSolidOrGradient(
                    dc,
                    surface,
                    options.BackgroundColor,
                    options.BackgroundColor2,
                    options.BackgroundGradientAngle,
                    MediaColor.FromArgb(255, 128, 128, 128));
                break;
            case 0:
            {
                var bitmap = LoadBitmap(options.BackgroundImagePath);
                if (bitmap != null)
                {
                    dc.DrawImage(bitmap, surface);
                }

                break;
            }
            case 3:
                DrawNineSlice(dc, options.BackgroundImagePath, surface, options.BackgroundMargins);
                break;
            case 4:
                DrawTiled(dc, options.BackgroundImagePath, surface);
                break;
        }
    }

    private void DrawSolidOrGradient(
        DrawingContext dc,
        Rect bounds,
        string? colorText,
        string? color2Text,
        double angle,
        MediaColor fallback)
    {
        var color = SkinColors.Parse(colorText, fallback);
        var second = string.IsNullOrWhiteSpace(color2Text)
            ? color
            : SkinColors.Parse(color2Text, color);
        if (color.A == 0 && second.A == 0)
        {
            return;
        }

        MediaBrush fill;
        if (color == second)
        {
            fill = GetBrush(color);
        }
        else
        {
            var start = FindEdgePoint(angle + 180, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            var end = FindEdgePoint(angle, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            var gradient = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = start,
                EndPoint = end
            };
            gradient.GradientStops.Add(new GradientStop(color, 0));
            gradient.GradientStops.Add(new GradientStop(second, 1));
            gradient.Freeze();
            fill = gradient;
        }

        dc.DrawRectangle(fill, null, bounds);
    }

    private void DrawNineSlice(
        DrawingContext dc,
        string path,
        Rect bounds,
        (double Left, double Top, double Right, double Bottom) margins)
    {
        var bitmap = LoadBitmap(path);
        if (bitmap == null)
        {
            return;
        }

        var (stamp, _) = GetFileStamp(path);
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{path}|{stamp}|{bounds.Width:F2}|{bounds.Height:F2}|{margins.Left:F2},{margins.Top:F2},{margins.Right:F2},{margins.Bottom:F2}");
        if (!_backgrounds.TryGetValue(key, out var cache))
        {
            cache = new BackgroundCacheEntry
            {
                Key = key,
                Slices = BuildNineSlices(bitmap, bounds, margins)
            };
            _backgrounds[key] = cache;
        }

        foreach (var (source, destination) in cache.Slices)
        {
            dc.DrawImage(source, destination);
        }
    }

    private static List<(ImageSource Source, Rect Destination)> BuildNineSlices(
        BitmapSource bitmap,
        Rect bounds,
        (double Left, double Top, double Right, double Bottom) margins)
    {
        var slices = new List<(ImageSource, Rect)>();
        var pixelWidth = Math.Max(1, bitmap.PixelWidth);
        var pixelHeight = Math.Max(1, bitmap.PixelHeight);

        var left = Math.Clamp(margins.Left, 0, pixelWidth);
        var right = Math.Clamp(margins.Right, 0, pixelWidth - left);
        var top = Math.Clamp(margins.Top, 0, pixelHeight);
        var bottom = Math.Clamp(margins.Bottom, 0, pixelHeight - top);

        var destLeft = Math.Clamp(left, 0, bounds.Width);
        var destRight = Math.Clamp(right, 0, bounds.Width - destLeft);
        var destTop = Math.Clamp(top, 0, bounds.Height);
        var destBottom = Math.Clamp(bottom, 0, bounds.Height - destTop);

        double[] sourceX = { 0, left, pixelWidth - right, pixelWidth };
        double[] sourceY = { 0, top, pixelHeight - bottom, pixelHeight };
        double[] targetX = { bounds.Left, bounds.Left + destLeft, bounds.Right - destRight, bounds.Right };
        double[] targetY = { bounds.Top, bounds.Top + destTop, bounds.Bottom - destBottom, bounds.Bottom };

        for (var row = 0; row < 3; row++)
        {
            var sourceTop = (int)Math.Round(sourceY[row]);
            var sourceBottom = (int)Math.Round(sourceY[row + 1]);
            var targetTop = targetY[row];
            var targetBottom = targetY[row + 1];
            if (sourceBottom <= sourceTop || targetBottom - targetTop <= Epsilon)
            {
                continue;
            }

            for (var column = 0; column < 3; column++)
            {
                var sourceLeft = (int)Math.Round(sourceX[column]);
                var sourceRight = (int)Math.Round(sourceX[column + 1]);
                var targetLeft = targetX[column];
                var targetRight = targetX[column + 1];
                if (sourceRight <= sourceLeft || targetRight - targetLeft <= Epsilon)
                {
                    continue;
                }

                try
                {
                    var cropped = new CroppedBitmap(
                        bitmap,
                        new Int32Rect(
                            sourceLeft,
                            sourceTop,
                            sourceRight - sourceLeft,
                            sourceBottom - sourceTop));
                    cropped.Freeze();
                    slices.Add((cropped, new Rect(
                        targetLeft,
                        targetTop,
                        targetRight - targetLeft,
                        targetBottom - targetTop)));
                }
                catch
                {
                    // Skip invalid slices.
                }
            }
        }

        return slices;
    }

    private void DrawTiled(DrawingContext dc, string path, Rect bounds)
    {
        var bitmap = LoadBitmap(path);
        if (bitmap == null)
        {
            return;
        }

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
        brush.Freeze();
        dc.DrawRectangle(brush, null, bounds);
    }

    private static Point FindEdgePoint(double angle, double left, double top, double right, double bottom)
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
        return new Point(
            left + width / 2.0 + halfArea * cosAxis * Math.Cos(radians),
            top + height / 2.0 + halfArea * cosAxis * Math.Sin(radians));
    }

    // ---- Meters ----

    private void DrawMeter(DrawingContext dc, SkinRuntime runtime, SkinMeter meter)
    {
        if (meter.Hidden)
        {
            return;
        }

        switch (meter.Kind)
        {
            case SkinMeterKind.String:
                DrawStringMeter(dc, runtime, meter);
                break;
            case SkinMeterKind.Image:
                DrawImageMeter(dc, runtime, meter);
                break;
            case SkinMeterKind.Shape:
                DrawShapeMeter(dc, runtime, meter);
                break;
        }
    }

    private void DrawMeterBackground(DrawingContext dc, SkinMeter meter, Rect bounds)
    {
        if (bounds.Width <= Epsilon || bounds.Height <= Epsilon)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(meter.SolidColorText) &&
            string.IsNullOrWhiteSpace(meter.SolidColor2Text))
        {
            return;
        }

        DrawSolidOrGradient(
            dc,
            bounds,
            meter.SolidColorText,
            meter.SolidColor2Text,
            meter.GradientAngleValue,
            Colors.Transparent);
    }

    private void DrawStringMeter(DrawingContext dc, SkinRuntime runtime, SkinMeter meter)
    {
        var bounds = new Rect(meter.X, meter.Y, meter.Width, meter.Height);
        DrawMeterBackground(dc, meter, bounds);

        var cache = GetTextCache(runtime, meter);
        if (cache.Lines.Count == 0)
        {
            return;
        }

        var rotated = Math.Abs(meter.TextAngle) > Epsilon;
        if (rotated)
        {
            dc.PushTransform(new RotateTransform(
                meter.TextAngle,
                bounds.X + bounds.Width / 2.0,
                bounds.Y + bounds.Height / 2.0));
        }

        try
        {
            var startX = bounds.X;
            if (meter.HasExplicitWidth)
            {
                if (meter.CenterHorizontal)
                {
                    startX = bounds.X + (bounds.Width - cache.MaxWidth) / 2.0;
                }
                else if (meter.RightHorizontal)
                {
                    startX = bounds.X + bounds.Width - cache.MaxWidth;
                }
            }

            var y = bounds.Y;
            if (meter.HasExplicitHeight)
            {
                if (meter.MiddleVertical)
                {
                    y = bounds.Y + (bounds.Height - cache.TotalHeight) / 2.0;
                }
                else if (meter.BottomVertical)
                {
                    y = bounds.Y + bounds.Height - cache.TotalHeight;
                }
            }

            foreach (var line in cache.Lines)
            {
                if (line.Whole != null)
                {
                    var lineX = startX;
                    if (meter.HasExplicitWidth)
                    {
                        if (meter.CenterHorizontal)
                        {
                            lineX = bounds.X + (bounds.Width - line.Width) / 2.0;
                        }
                        else if (meter.RightHorizontal)
                        {
                            lineX = bounds.X + bounds.Width - line.Width;
                        }
                    }

                    dc.DrawText(line.Whole, new Point(lineX, y));
                }
                else if (line.Glyphs != null)
                {
                    var lineX = startX;
                    if (meter.HasExplicitWidth)
                    {
                        if (meter.CenterHorizontal)
                        {
                            lineX = bounds.X + (bounds.Width - line.Width) / 2.0;
                        }
                        else if (meter.RightHorizontal)
                        {
                            lineX = bounds.X + bounds.Width - line.Width;
                        }
                    }

                    foreach (var glyph in line.Glyphs)
                    {
                        dc.DrawText(glyph.Text, new Point(lineX + glyph.Leading, y));
                        lineX += glyph.Leading + glyph.Width + glyph.Trailing;
                    }
                }

                y += line.Height;
            }
        }
        finally
        {
            if (rotated)
            {
                dc.Pop();
            }
        }
    }

    private TextRenderCache GetTextCache(SkinRuntime runtime, SkinMeter meter)
    {
        var color = SkinColors.Parse(meter.FontColorText, Colors.White);
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{meter.Text}\u0001{meter.FontFace}\u0001{meter.FontSizeDip:F4}\u0001{meter.FontWeight}\u0001{meter.Italic}\u0001{color}\u0001{meter.CharacterLeading:F4}\u0001{meter.CharacterTrailing:F4}");

        if (_textCaches.TryGetValue(meter.Section, out var existing) &&
            string.Equals(existing.Key, key, StringComparison.Ordinal))
        {
            return existing;
        }

        var brush = GetBrush(color);
        var typeface = meter.CreateTypeface();
        var leading = meter.CharacterLeading;
        var trailing = meter.CharacterTrailing;
        var hasSpacing = Math.Abs(leading) > Epsilon || Math.Abs(trailing) > Epsilon;

        FormattedText Format(string text)
        {
            return new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                System.Windows.FlowDirection.LeftToRight,
                typeface,
                meter.FontSizeDip,
                brush,
                1.0);
        }

        var lines = new List<TextRenderLine>();
        var cache = new TextRenderCache { Key = key };
        var text = meter.Text ?? string.Empty;
        var rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var rawLine in rawLines)
        {
            var reference = Format(rawLine.Length == 0 ? " " : rawLine);
            var line = new TextRenderLine { Height = reference.Height };
            if (rawLine.Length == 0)
            {
                line.Width = 0;
            }
            else if (!hasSpacing)
            {
                line.Whole = reference;
                line.Width = reference.WidthIncludingTrailingWhitespace;
            }
            else
            {
                var glyphs = new List<TextRenderGlyph>(rawLine.Length);
                var width = 0.0;
                foreach (var ch in rawLine)
                {
                    var formatted = Format(ch.ToString());
                    var glyphWidth = formatted.WidthIncludingTrailingWhitespace;
                    glyphs.Add(new TextRenderGlyph
                    {
                        Text = formatted,
                        Width = glyphWidth,
                        Leading = leading,
                        Trailing = trailing
                    });
                    width += leading + glyphWidth + trailing;
                }

                line.Glyphs = glyphs;
                line.Width = width;
            }

            cache.MaxWidth = Math.Max(cache.MaxWidth, line.Width);
            cache.TotalHeight += line.Height;
            lines.Add(line);
        }

        cache.Lines = lines;
        _textCaches[meter.Section] = cache;
        return cache;
    }

    private void DrawImageMeter(DrawingContext dc, SkinRuntime runtime, SkinMeter meter)
    {
        var bounds = new Rect(meter.X, meter.Y, meter.Width, meter.Height);
        if (bounds.Width <= Epsilon || bounds.Height <= Epsilon)
        {
            return;
        }

        DrawMeterBackground(dc, meter, bounds);

        if (string.IsNullOrWhiteSpace(meter.ImagePath))
        {
            return;
        }

        var bitmap = LoadBitmap(meter.ImagePath);
        if (bitmap == null)
        {
            return;
        }

        var alpha = 1.0;
        if (!string.IsNullOrWhiteSpace(meter.ImageAlphaText))
        {
            var value = runtime.EvaluateNumber(meter.ImageAlphaText, 255);
            alpha = Math.Clamp(value / 255.0, 0.0, 1.0);
        }

        if (alpha <= Epsilon)
        {
            return;
        }

        var tint = string.IsNullOrWhiteSpace(meter.ImageTint)
            ? Colors.Transparent
            : SkinColors.Parse(meter.ImageTint, Colors.Transparent);
        var stretch = meter.ImagePreserveAspectRatio ? Stretch.Uniform : Stretch.Fill;

        var needsOpacity = alpha < 0.999;
        if (needsOpacity)
        {
            dc.PushOpacity(alpha);
        }

        try
        {
            if (tint.A > 0)
            {
                var mask = new ImageBrush(bitmap)
                {
                    Stretch = stretch,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center
                };
                mask.Freeze();
                dc.PushOpacityMask(mask);
                dc.DrawRectangle(GetBrush(tint), null, bounds);
                dc.Pop();
            }
            else if (meter.ImagePreserveAspectRatio)
            {
                var sourceWidth = bitmap.Width;
                var sourceHeight = bitmap.Height;
                if (sourceWidth <= Epsilon || sourceHeight <= Epsilon)
                {
                    return;
                }

                var scale = Math.Min(bounds.Width / sourceWidth, bounds.Height / sourceHeight);
                var width = sourceWidth * scale;
                var height = sourceHeight * scale;
                var dest = new Rect(
                    bounds.X + (bounds.Width - width) / 2.0,
                    bounds.Y + (bounds.Height - height) / 2.0,
                    width,
                    height);
                dc.DrawImage(bitmap, dest);
            }
            else
            {
                dc.DrawImage(bitmap, bounds);
            }
        }
        finally
        {
            if (needsOpacity)
            {
                dc.Pop();
            }
        }
    }

    private void DrawShapeMeter(DrawingContext dc, SkinRuntime runtime, SkinMeter meter)
    {
        var originX = meter.X - meter.ShapeMinX;
        var originY = meter.Y - meter.ShapeMinY;

        foreach (var shape in meter.Shapes)
        {
            var x = originX + shape.X;
            var y = originY + shape.Y;
            var width = shape.Width;
            var height = shape.Height;
            var rect = new Rect(
                Math.Min(x, x + width),
                Math.Min(y, y + height),
                Math.Abs(width),
                Math.Abs(height));

            var rotated = Math.Abs(shape.Rotation) > Epsilon;
            if (rotated)
            {
                dc.PushTransform(new RotateTransform(
                    shape.Rotation,
                    rect.X + rect.Width / 2.0,
                    rect.Y + rect.Height / 2.0));
            }

            try
            {
                var fill = CreateShapeBrush(shape.FillColor, shape.FillGradient, shape.FillGradientAngle, rect);
                var stroke = shape.StrokeWidth > 0
                    ? CreateShapeBrush(shape.StrokeColor, shape.StrokeGradient, shape.StrokeGradientAngle, rect)
                    : null;

                if (shape.Kind == SkinShapeKind.Line || Math.Abs(width) < 0.001 || Math.Abs(height) < 0.001)
                {
                    var lineBrush = stroke ?? fill ?? GetBrush(Colors.Black);
                    var thickness = shape.StrokeWidth > 0 ? shape.StrokeWidth : 1.0;
                    var pen = new MediaPen(lineBrush, thickness)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round,
                        DashStyle = shape.StrokeDashed ? DashStyles.Dash : DashStyles.Solid
                    };
                    pen.Freeze();
                    dc.DrawLine(pen, new Point(x, y), new Point(x + width, y + height));
                    continue;
                }

                var pen2 = stroke != null
                    ? new MediaPen(stroke, Math.Max(0.01, shape.StrokeWidth))
                    {
                        LineJoin = PenLineJoin.Round,
                        DashStyle = shape.StrokeDashed ? DashStyles.Dash : DashStyles.Solid
                    }
                    : null;
                pen2?.Freeze();

                if (shape.Kind == SkinShapeKind.Ellipse)
                {
                    dc.DrawEllipse(fill, pen2, new Point(rect.X + rect.Width / 2.0, rect.Y + rect.Height / 2.0), rect.Width / 2.0, rect.Height / 2.0);
                }
                else
                {
                    var radiusX = Math.Min(shape.RadiusX, rect.Width / 2.0);
                    var radiusY = Math.Min(shape.RadiusY, rect.Height / 2.0);
                    dc.DrawRoundedRectangle(fill, pen2, rect, Math.Max(0, radiusX), Math.Max(0, radiusY));
                }
            }
            finally
            {
                if (rotated)
                {
                    dc.Pop();
                }
            }
        }
    }

    private MediaBrush? CreateShapeBrush(
        string colorText,
        IReadOnlyList<SkinShapeGradientStop>? gradient,
        double angle,
        Rect bounds)
    {
        if (gradient != null && gradient.Count > 0)
        {
            var gradientBrush = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = FindEdgePoint(angle + 180, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
                EndPoint = FindEdgePoint(angle, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
            };
            foreach (var stop in gradient)
            {
                gradientBrush.GradientStops.Add(new GradientStop(stop.Color, stop.Offset));
            }

            gradientBrush.Freeze();
            return gradientBrush;
        }

        if (string.IsNullOrWhiteSpace(colorText))
        {
            return null;
        }

        var color = SkinColors.Parse(colorText, Colors.Transparent);
        return color.A > 0 ? GetBrush(color) : null;
    }

    // ---- Brushes / bitmaps ----

    private MediaBrush GetBrush(MediaColor color)
    {
        if (!_brushes.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            brush.Freeze();
            _brushes[color] = brush;
        }

        return brush;
    }

    private BitmapSource? LoadBitmap(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }

        if (!File.Exists(fullPath))
        {
            return null;
        }

        var (stamp, _) = GetFileStamp(fullPath);
        if (_bitmaps.TryGetValue(fullPath, out var cached) && cached.Stamp == stamp)
        {
            return cached.Bitmap;
        }

        try
        {
            var frame = LoadBitmapCore(fullPath);
            _bitmaps[fullPath] = new BitmapCacheEntry(stamp, frame);
            return frame;
        }
        catch
        {
            _bitmaps[fullPath] = new BitmapCacheEntry(stamp, null);
            return null;
        }
    }

    private static BitmapSource LoadBitmapCore(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(
            stream,
            BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();
        return frame;
    }

    private static (long Stamp, DateTime WriteTime) GetFileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return (info.Length ^ info.LastWriteTimeUtc.Ticks, info.LastWriteTimeUtc);
        }
        catch
        {
            return (0, DateTime.MinValue);
        }
    }

    private sealed class TextRenderCache
    {
        public string Key { get; set; } = string.Empty;
        public List<TextRenderLine> Lines { get; set; } = new();
        public double MaxWidth { get; set; }
        public double TotalHeight { get; set; }
    }

    private sealed class TextRenderLine
    {
        public FormattedText? Whole { get; set; }
        public List<TextRenderGlyph>? Glyphs { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    private sealed class TextRenderGlyph
    {
        public FormattedText Text { get; set; } = null!;
        public double Width { get; set; }
        public double Leading { get; set; }
        public double Trailing { get; set; }
    }

    private sealed record BitmapCacheEntry(long Stamp, BitmapSource? Bitmap);

    private sealed class BackgroundCacheEntry
    {
        public string Key { get; set; } = string.Empty;
        public List<(ImageSource Source, Rect Destination)> Slices { get; set; } = new();
    }
}
