using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WillowTools.Core.Widgets.Rainmeter;

public sealed partial class RainmeterSkin
{
    private static readonly Regex ShapeOptionPattern = new(@"^Shape(\d*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MeasureNameOptionPattern = new(@"^MeasureName(\d*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // AnchorX/AnchorY mirror Rainmeter's meter X/Y anchor point (the option
    // value before StringAlign adjustments). Width/Height are already zero for
    // hidden meters, matching Rainmeter's GetW()/GetH() behaviour.
    private readonly record struct LayoutBox(double AnchorX, double AnchorY, double Width, double Height)
    {
        public double Right => AnchorX + Width;

        public double Bottom => AnchorY + Height;
    }

    private (List<RainmeterMeter> Meters, double Width, double Height) BuildMeters()
    {
        var result = new List<RainmeterMeter>();
        LayoutBox? previous = null;
        double? minLeft = null;
        double? minTop = null;
        double? maxRight = null;
        double? maxBottom = null;

        void IncludeBounds(double left, double top, double width, double height)
        {
            var right = left + width;
            var bottom = top + height;
            minLeft = minLeft.HasValue ? Math.Min(minLeft.Value, left) : left;
            minTop = minTop.HasValue ? Math.Min(minTop.Value, top) : top;
            maxRight = maxRight.HasValue ? Math.Max(maxRight.Value, right) : right;
            maxBottom = maxBottom.HasValue ? Math.Max(maxBottom.Value, bottom) : bottom;
        }

        foreach (var sectionName in _sectionOrder)
        {
            var values = _sections[sectionName];
            if (!values.TryGetValue("Meter", out var meterType) || string.IsNullOrWhiteSpace(meterType))
            {
                continue;
            }

            var anchorX = ResolveCoordinate(GetRaw(values, "X"), isX: true, previous);
            var anchorY = ResolveCoordinate(GetRaw(values, "Y"), isX: false, previous);
            var hidden = ResolveBool(GetRaw(values, "Hidden"));
            var kind = meterType.Trim();

            if (kind.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                BuildStringMeter(sectionName, values, anchorX, anchorY, hidden, result, IncludeBounds, ref previous);
                continue;
            }

            if (kind.Equals("Image", StringComparison.OrdinalIgnoreCase))
            {
                var explicitWidth = ResolveOptionalPositive(GetRaw(values, "W"));
                var explicitHeight = ResolveOptionalPositive(GetRaw(values, "H"));
                var imagePath = ResolveImagePath(values);
                TryGetImageSize(imagePath, out var naturalWidth, out var naturalHeight);
                if (naturalWidth <= 0 || naturalHeight <= 0)
                {
                    naturalWidth = 100;
                    naturalHeight = 100;
                }

                double width;
                double height;
                if (explicitWidth > 0 && explicitHeight > 0)
                {
                    width = explicitWidth;
                    height = explicitHeight;
                }
                else if (explicitWidth > 0)
                {
                    width = explicitWidth;
                    height = explicitWidth * naturalHeight / naturalWidth;
                }
                else if (explicitHeight > 0)
                {
                    height = explicitHeight;
                    width = explicitHeight * naturalWidth / naturalHeight;
                }
                else
                {
                    width = naturalWidth;
                    height = naturalHeight;
                }

                if (hidden)
                {
                    width = 0;
                    height = 0;
                }

                var imageMeter = new RainmeterMeter(
                    this,
                    sectionName,
                    RainmeterMeterKind.Image,
                    string.Empty,
                    Array.Empty<string>(),
                    "Segoe UI",
                    12,
                    "255,255,255,255",
                    string.Empty,
                    "Left",
                    string.Empty,
                    400,
                    false,
                    false,
                    anchorX,
                    anchorY,
                    width,
                    height,
                    explicitWidth > 0,
                    explicitHeight > 0,
                    hidden,
                    imagePath,
                    ResolveStringOption(GetRaw(values, "ImageTint")),
                    Array.Empty<RainmeterShape>());

                if (hidden)
                {
                    previous = new LayoutBox(anchorX, anchorY, 0, 0);
                }
                else
                {
                    result.Add(imageMeter);
                    IncludeBounds(anchorX, anchorY, width, height);
                    previous = new LayoutBox(anchorX, anchorY, width, height);
                }

                continue;
            }

            if (kind.Equals("Shape", StringComparison.OrdinalIgnoreCase))
            {
                var shapes = ParseShapes(
                    values,
                    out var shapeMinX,
                    out var shapeMinY,
                    out var shapeMaxX,
                    out var shapeMaxY);
                var width = Math.Max(0, shapeMaxX - shapeMinX);
                var height = Math.Max(0, shapeMaxY - shapeMinY);
                var visibleLeft = anchorX + shapeMinX;
                var visibleTop = anchorY + shapeMinY;

                if (hidden)
                {
                    previous = new LayoutBox(anchorX, anchorY, 0, 0);
                    continue;
                }

                var shapeMeter = new RainmeterMeter(
                    this,
                    sectionName,
                    RainmeterMeterKind.Shape,
                    string.Empty,
                    Array.Empty<string>(),
                    "Segoe UI",
                    12,
                    "255,255,255,255",
                    string.Empty,
                    "Left",
                    string.Empty,
                    400,
                    false,
                    false,
                    anchorX,
                    anchorY,
                    width,
                    height,
                    false,
                    false,
                    false,
                    string.Empty,
                    string.Empty,
                    shapes);

                result.Add(shapeMeter);
                IncludeBounds(visibleLeft, visibleTop, width, height);
                previous = new LayoutBox(
                    anchorX,
                    anchorY,
                    Math.Max(0, shapeMaxX),
                    Math.Max(0, shapeMaxY));
                continue;
            }

            // Unsupported meters still take part in relative positioning.
            var boxWidth = ResolveOptionalPositive(GetRaw(values, "W"));
            var boxHeight = ResolveOptionalPositive(GetRaw(values, "H"));
            if (hidden)
            {
                boxWidth = 0;
                boxHeight = 0;
            }

            previous = new LayoutBox(anchorX, anchorY, boxWidth, boxHeight);
        }

        var offsetLeft = minLeft ?? 0;
        var offsetTop = minTop ?? 0;
        var boundsWidth = (maxRight ?? 0) - offsetLeft;
        var boundsHeight = (maxBottom ?? 0) - offsetTop;

        var normalized = new List<RainmeterMeter>(result.Count);
        foreach (var meter in result)
        {
            normalized.Add(meter.Shifted(-offsetLeft, -offsetTop));
        }

        var widthFinal = Math.Max(1, boundsWidth + 8);
        var heightFinal = Math.Max(1, boundsHeight + 8);
        return (normalized, widthFinal, heightFinal);
    }

    private void BuildStringMeter(
        string sectionName,
        Dictionary<string, string> values,
        double anchorX,
        double anchorY,
        bool hidden,
        List<RainmeterMeter> result,
        Action<double, double, double, double> includeBounds,
        ref LayoutBox? previous)
    {
        var measureNames = CollectMeasureNames(values);
        var face = ResolveStringOption(GetRaw(values, "FontFace"));
        if (string.IsNullOrWhiteSpace(face))
        {
            face = "Segoe UI";
        }

        var fontSize = ResolveNumber(GetRaw(values, "FontSize"), 12);
        if (fontSize <= 0)
        {
            fontSize = 12;
        }

        var fontWeight = 400;
        var stringStyle = ResolveStringOption(GetRaw(values, "StringStyle"));
        if (stringStyle.Contains("Bold", StringComparison.OrdinalIgnoreCase))
        {
            fontWeight = 700;
        }

        var italic = stringStyle.Contains("Italic", StringComparison.OrdinalIgnoreCase);
        var fontWeightRaw = GetRaw(values, "FontWeight");
        if (fontWeightRaw != null)
        {
            var weightValue = ResolveNumber(fontWeightRaw, fontWeight);
            if (weightValue >= 1 && weightValue <= 999)
            {
                fontWeight = (int)Math.Round(weightValue);
            }
        }

        var fontColor = ResolveStringOption(GetRaw(values, "FontColor"));
        if (fontColor.Length == 0)
        {
            fontColor = "255,255,255,255";
        }

        var solidColor = ResolveStringOption(GetRaw(values, "SolidColor"));
        var align = ResolveStringOption(GetRaw(values, "StringAlign"));
        if (align.Length == 0)
        {
            align = "Left";
        }

        var stringCase = ResolveStringOption(GetRaw(values, "StringCase"));
        var autoScale = ResolveBool(GetRaw(values, "Autoscale"));
        var textRaw = GetRaw(values, "Text");
        var template = textRaw != null
            ? StripSurroundingQuotes(ResolveVariables(textRaw))
            : measureNames.Count > 0 ? "%1" : string.Empty;

        var explicitWidth = ResolveOptionalPositive(GetRaw(values, "W"));
        var explicitHeight = ResolveOptionalPositive(GetRaw(values, "H"));
        var hasExplicitWidth = explicitWidth > 0;
        var hasExplicitHeight = explicitHeight > 0;

        var provisional = new RainmeterMeter(
            this,
            sectionName,
            RainmeterMeterKind.String,
            template,
            measureNames,
            face,
            fontSize,
            fontColor,
            solidColor,
            align,
            stringCase,
            fontWeight,
            italic,
            autoScale,
            0,
            0,
            0,
            0,
            hasExplicitWidth,
            hasExplicitHeight,
            hidden,
            string.Empty,
            string.Empty,
            Array.Empty<RainmeterShape>());

        var renderedText = provisional.ResolveText();
        var (measuredWidth, measuredHeight) = MeasureString(renderedText, face, provisional.FontSizeDip, fontWeight, italic);

        var width = hidden ? 0 : hasExplicitWidth ? explicitWidth : measuredWidth;
        var height = hidden ? 0 : hasExplicitHeight ? explicitHeight : measuredHeight;
        var upperAlign = align.ToUpperInvariant();
        var hCenter = upperAlign.Contains("CENTER");
        var hRight = !hCenter && upperAlign.Contains("RIGHT");
        var vBottom = upperAlign.Contains("BOTTOM");
        var vMiddle = upperAlign is "LEFTCENTER" or "RIGHTCENTER" or "CENTERCENTER";

        var left = hCenter ? anchorX - width / 2 : hRight ? anchorX - width : anchorX;
        var top = vBottom ? anchorY - height : vMiddle ? anchorY - height / 2 : anchorY;

        var meter = new RainmeterMeter(
            this,
            sectionName,
            RainmeterMeterKind.String,
            template,
            measureNames,
            face,
            fontSize,
            fontColor,
            solidColor,
            align,
            stringCase,
            fontWeight,
            italic,
            autoScale,
            left,
            top,
            width,
            height,
            hasExplicitWidth,
            hasExplicitHeight,
            hidden,
            string.Empty,
            string.Empty,
            Array.Empty<RainmeterShape>());

        if (hidden)
        {
            // Rainmeter hides a meter by making its W/H zero while keeping its
            // anchor in place for following r/R coordinates.
            previous = new LayoutBox(anchorX, anchorY, 0, 0);
        }
        else
        {
            result.Add(meter);
            includeBounds(left, top, width, height);
            previous = new LayoutBox(anchorX, anchorY, width, height);
        }
    }

    private static string? GetRaw(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : null;

    private double ResolveNumber(string? raw, double fallback)
    {
        if (raw == null)
        {
            return fallback;
        }

        var text = ResolveStringOption(raw);
        return text.Length == 0 ? fallback : EvaluateNumberText(text, fallback);
    }

    private double ResolveOptionalPositive(string? raw)
    {
        var value = ResolveNumber(raw, 0);
        return value > 0 ? value : 0;
    }

    private bool ResolveBool(string? raw)
    {
        if (raw == null)
        {
            return false;
        }

        var text = ResolveStringOption(raw);
        if (text.Length == 0)
        {
            return false;
        }

        if (text.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Math.Abs(EvaluateNumberText(text, 0)) > 0.0001;
    }

    private double ResolveCoordinate(string? raw, bool isX, LayoutBox? previous)
    {
        if (raw == null)
        {
            return 0;
        }

        var text = ResolveStringOption(raw);
        if (text.Length == 0)
        {
            return 0;
        }

        var relative = false;
        var relativeToEnd = false;
        var last = text[^1];
        if (last is 'r' or 'R')
        {
            relative = true;
            relativeToEnd = last == 'R';
            text = text[..^1].Trim();
        }

        var offset = text.Length == 0 ? 0 : EvaluateNumberText(text, 0);
        if (!relative || previous == null)
        {
            return offset;
        }

        var box = previous.Value;
        if (isX)
        {
            return (relativeToEnd ? box.Right : box.AnchorX) + offset;
        }

        return (relativeToEnd ? box.Bottom : box.AnchorY) + offset;
    }

    private double EvaluateNumberText(string text, double fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (RainmeterExpression.TryEvaluate(text, name => GetMeasureNumeric(name), out var value))
        {
            return value;
        }

        return ParseDouble(text, fallback);
    }

    private static List<string> CollectMeasureNames(Dictionary<string, string> values)
    {
        var found = new List<(int Order, string Name)>();
        foreach (var (key, value) in values)
        {
            var match = MeasureNameOptionPattern.Match(key);
            if (!match.Success)
            {
                continue;
            }

            var order = 1;
            if (match.Groups[1].Value.Length > 0 &&
                int.TryParse(match.Groups[1].Value, out var parsed))
            {
                order = parsed;
            }

            foreach (var part in value.Split(
                         ',',
                         StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                found.Add((order, part));
            }
        }

        found.Sort((a, b) => a.Order.CompareTo(b.Order));
        return found.Select(item => item.Name).ToList();
    }

    private string ResolveImagePath(Dictionary<string, string> values)
    {
        var imageRaw = ResolveStringOption(GetRaw(values, "ImageName"));
        var pathRaw = ResolveStringOption(GetRaw(values, "Path"));
        if (string.IsNullOrWhiteSpace(imageRaw) && pathRaw.Length > 0)
        {
            var measureNames = CollectMeasureNames(values);
            if (measureNames.Count > 0)
            {
                var value = EvaluateMeasure(measureNames[0]).Trim();
                if (IsSafeFileToken(value))
                {
                    var candidate = Path.Combine(pathRaw, value + ".png");
                    if (File.Exists(candidate))
                    {
                        imageRaw = candidate;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(imageRaw))
        {
            return string.Empty;
        }

        try
        {
            var resolved = imageRaw.Trim();
            var candidate = Path.IsPathRooted(resolved)
                ? resolved
                : Path.Combine(_skinDirectory, resolved);
            candidate = Path.GetFullPath(candidate);
            return File.Exists(candidate) ? candidate : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool IsSafeFileToken(string value)
    {
        if (value.Length == 0 || value.Length > 64)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!((char.IsLetterOrDigit(ch) && ch < 128) || ch == '_' || ch == '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetImageSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[24];
            if (stream.Read(header, 0, header.Length) >= 24 &&
                header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
                return width > 0 && height > 0;
            }

            stream.Position = 0;
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count > 0)
            {
                var frame = decoder.Frames[0];
                width = frame.PixelWidth;
                height = frame.PixelHeight;
                return width > 0 && height > 0;
            }
        }
        catch
        {
            // Dimensions stay unknown; callers fall back to a square.
        }

        return false;
    }

    private List<RainmeterShape> ParseShapes(
        Dictionary<string, string> values,
        out double minX,
        out double minY,
        out double maxX,
        out double maxY)
    {
        var shapes = new List<RainmeterShape>();
        var ordered = new List<(int Order, string Raw)>();
        foreach (var (key, value) in values)
        {
            var match = ShapeOptionPattern.Match(key);
            if (!match.Success)
            {
                continue;
            }

            var order = 1;
            if (match.Groups[1].Value.Length > 0 &&
                int.TryParse(match.Groups[1].Value, out var parsed))
            {
                order = parsed;
            }

            ordered.Add((order, value));
        }

        ordered.Sort((a, b) => a.Order.CompareTo(b.Order));
        foreach (var item in ordered)
        {
            var shape = ParseShape(ResolveOption(item.Raw));
            if (shape != null)
            {
                shapes.Add(shape);
            }
        }

        if (shapes.Count == 0)
        {
            minX = minY = maxX = maxY = 0;
            return shapes;
        }

        minX = shapes.Min(s => Math.Min(s.X, s.X + s.Width));
        minY = shapes.Min(s => Math.Min(s.Y, s.Y + s.Height));
        maxX = shapes.Max(s => Math.Max(s.X, s.X + s.Width));
        maxY = shapes.Max(s => Math.Max(s.Y, s.Y + s.Height));
        return shapes;
    }

    private RainmeterShape? ParseShape(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var segments = SplitTopLevel(raw, '|');
        if (segments.Count == 0)
        {
            return null;
        }

        var definition = segments[0].Trim();
        var space = definition.IndexOfAny(new[] { ' ', '\t' });
        if (space <= 0)
        {
            return null;
        }

        var type = definition[..space].Trim().ToLowerInvariant();
        var args = SplitTopLevel(definition[(space + 1)..], ',')
            .Select(token => EvaluateNumberText(token.Trim(), 0))
            .ToList();

        var fill = "255,255,255,255";
        var stroke = "0,0,0,255";
        var strokeWidth = 1d;
        foreach (var segment in segments.Skip(1))
        {
            var modifier = segment.Trim();
            if (modifier.Length == 0)
            {
                continue;
            }

            if (modifier.StartsWith("Fill", StringComparison.OrdinalIgnoreCase))
            {
                var rest = modifier[4..].Trim();
                fill = rest.StartsWith("Color", StringComparison.OrdinalIgnoreCase)
                    ? rest[5..].Trim()
                    : string.Empty;
            }
            else if (modifier.StartsWith("StrokeWidth", StringComparison.OrdinalIgnoreCase))
            {
                strokeWidth = Math.Max(0, EvaluateNumberText(modifier[11..].Trim(), 1));
            }
            else if (modifier.StartsWith("Stroke", StringComparison.OrdinalIgnoreCase))
            {
                var rest = modifier[6..].Trim();
                if (rest.StartsWith("Color", StringComparison.OrdinalIgnoreCase))
                {
                    stroke = rest[5..].Trim();
                }
            }
        }

        if (type == "rectangle" && args.Count >= 4)
        {
            var radiusX = args.Count > 4 ? Math.Max(0, args[4]) : 0;
            var radiusY = args.Count > 5 ? Math.Max(0, args[5]) : radiusX;
            return new RainmeterShape
            {
                Kind = RainmeterShapeKind.Rectangle,
                X = args[0],
                Y = args[1],
                Width = args[2],
                Height = args[3],
                RadiusX = radiusX,
                RadiusY = radiusY,
                FillColor = fill,
                StrokeColor = stroke,
                StrokeWidth = strokeWidth
            };
        }

        if (type == "ellipse" && args.Count >= 3)
        {
            var radiusX = Math.Max(0, args[2]);
            var radiusY = args.Count > 3 ? Math.Max(0, args[3]) : radiusX;
            return new RainmeterShape
            {
                Kind = RainmeterShapeKind.Ellipse,
                X = args[0] - radiusX,
                Y = args[1] - radiusY,
                Width = radiusX * 2,
                Height = radiusY * 2,
                FillColor = fill,
                StrokeColor = stroke,
                StrokeWidth = strokeWidth
            };
        }

        if (type == "line" && args.Count >= 4)
        {
            return new RainmeterShape
            {
                Kind = RainmeterShapeKind.Line,
                X = args[0],
                Y = args[1],
                Width = args[2] - args[0],
                Height = args[3] - args[1],
                FillColor = string.Empty,
                StrokeColor = stroke,
                StrokeWidth = strokeWidth
            };
        }

        return null;
    }

    private static List<string> SplitTopLevel(string input, char separator)
    {
        var result = new List<string>();
        var depth = 0;
        var inQuotes = false;
        var start = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (inQuotes)
            {
                continue;
            }

            if (ch is '(' or '[')
            {
                depth++;
            }
            else if (ch is ')' or ']')
            {
                if (depth > 0)
                {
                    depth--;
                }
            }
            else if (ch == separator && depth == 0)
            {
                result.Add(input[start..i]);
                start = i + 1;
            }
        }

        result.Add(input[start..]);
        return result;
    }

    private (double Width, double Height) MeasureString(
        string text,
        string fontFace,
        double fontSizeDip,
        int fontWeight,
        bool italic)
    {
        try
        {
            var family = RainmeterFontResolver.Resolve(fontFace, FontsDirectory);
            var typeface = new Typeface(
                family,
                italic ? FontStyles.Italic : FontStyles.Normal,
                FontWeight.FromOpenTypeWeight(Math.Clamp(fontWeight, 1, 999)),
                FontStretches.Normal);
            var lines = string.IsNullOrEmpty(text)
                ? new[] { string.Empty }
                : text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            double width = 0;
            double height = 0;
            foreach (var line in lines)
            {
                var content = line.Length == 0 ? " " : line;
                var formatted = new FormattedText(
                    content,
                    CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight,
                    typeface,
                    fontSizeDip,
                    System.Windows.Media.Brushes.White,
                    1.0);
                width = Math.Max(width, line.Length == 0 ? 0 : formatted.WidthIncludingTrailingWhitespace);
                height += formatted.Height;
            }

            return (width, height);
        }
        catch
        {
            var size = Math.Max(8, fontSizeDip);
            var lines = string.IsNullOrEmpty(text)
                ? new[] { string.Empty }
                : text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var longest = Math.Max(1, lines.Max(line => line.Length));
            var lineHeight = size * 1.35;
            return (longest * size * 0.58, lineHeight * lines.Length);
        }
    }
}
