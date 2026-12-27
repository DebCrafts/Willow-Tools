using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace WillowTools.Core.Widgets.Engine;

public enum SkinMeterKind
{
    String,
    Image,
    Shape,
    Unsupported
}

public enum SkinShapeKind
{
    Rectangle,
    Ellipse,
    Line
}

public sealed class SkinShapeGradientStop
{
    public MediaColor Color { get; init; }

    public double Offset { get; init; }
}

public sealed class SkinShape
{
    public SkinShapeKind Kind { get; init; }

    /// <summary>Shape bounds relative to the meter's anchor.</summary>
    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public double RadiusX { get; init; }

    public double RadiusY { get; init; }

    public string FillColor { get; init; } = string.Empty;

    public string StrokeColor { get; init; } = string.Empty;

    public double StrokeWidth { get; init; }

    public bool StrokeDashed { get; init; }

    public double Rotation { get; init; }

    public IReadOnlyList<SkinShapeGradientStop>? FillGradient { get; init; }

    public double FillGradientAngle { get; init; }

    public IReadOnlyList<SkinShapeGradientStop>? StrokeGradient { get; init; }

    public double StrokeGradientAngle { get; init; }
}

/// <summary>
/// Anchor and measured size of a meter used for relative positioning of the
/// next meter. Width/Height are zero for hidden meters while the anchor stays
/// intact, matching Rainmeter's GetX(true)/GetY(true)/GetW()/GetH().
/// </summary>
internal readonly record struct MeterBox(double AnchorX, double AnchorY, double Width, double Height)
{
    public double Right => AnchorX + Width;

    public double Bottom => AnchorY + Height;
}

public sealed class SkinMeter
{
    private static readonly Regex ShapeOptionPattern = new(@"^Shape(\d*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MeasureNameOptionPattern = new(@"^MeasureName(\d*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PlaceholderPattern = new(@"%(\d+)", RegexOptions.Compiled);

    private readonly SkinRuntime _runtime;
    private readonly Dictionary<string, string> _raw;
    private readonly Dictionary<string, string> _layoutOptions = new(StringComparer.OrdinalIgnoreCase);

    private string? _parsedShapesKey;
    private List<SkinShape> _shapes = new();
    private double _shapeMinX;
    private double _shapeMinY;
    private double _shapeMaxX;
    private double _shapeMaxY;
    private double _characterLeading;
    private double _characterTrailing;
    private string? _spacingKey;
    private List<string>? _measureNames;
    private string? _measureNamesKey;

    private double _unshiftedX;
    private double _unshiftedY;

    internal SkinMeter(SkinRuntime runtime, string sectionName, SkinMeterKind kind, IDictionary<string, string> rawOptions)
    {
        _runtime = runtime;
        Section = sectionName;
        Kind = kind;
        _raw = new Dictionary<string, string>(rawOptions, StringComparer.OrdinalIgnoreCase);
        Group = GetOption("Group").Trim();
    }

    public string Section { get; }

    public SkinMeterKind Kind { get; }

    public string Group { get; }

    public bool? ToolTipHidden => HasOption("ToolTipHidden") ? GetBoolOption("ToolTipHidden") : null;

    // ---- Layout state (recomputed on every skin update) ----

    public bool Hidden { get; private set; }

    /// <summary>Resolved X/Y option before StringAlign adjustments.</summary>
    public double AnchorX { get; private set; }

    public double AnchorY { get; private set; }

    /// <summary>Visual bounds relative to the normalized skin surface.</summary>
    public double X { get; private set; }

    public double Y { get; private set; }

    public double Width { get; private set; }

    public double Height { get; private set; }

    public bool HasExplicitWidth { get; private set; }

    public bool HasExplicitHeight { get; private set; }

    public bool IsVisible => !Hidden && Width > 0.01 && Height > 0.01;

    // ---- String rendering state ----

    public string Text { get; private set; } = string.Empty;

    public string FontFace { get; private set; } = "Segoe UI";

    public double FontSize { get; private set; } = 12;

    public double FontSizeDip => Math.Max(6, FontSize * 96.0 / 72.0);

    public int FontWeight { get; private set; } = 400;

    public bool Italic { get; private set; }

    public string FontColorText { get; private set; } = "255,255,255,255";

    public string SolidColorText { get; private set; } = string.Empty;

    public string SolidColor2Text { get; private set; } = string.Empty;

    public double GradientAngleValue { get; private set; }

    public string StringAlign { get; private set; } = "Left";

    public string StringCase { get; private set; } = string.Empty;

    public bool AutoScale { get; private set; }

    public bool AutoScaleIs1000 { get; private set; }

    public double ScaleValue { get; private set; } = 1.0;

    public double TextAngle { get; private set; }

    public double CharacterLeading => _characterLeading;

    public double CharacterTrailing => _characterTrailing;

    public bool CenterHorizontal => StringAlign.Contains("CENTER", StringComparison.OrdinalIgnoreCase);

    public bool RightHorizontal =>
        !CenterHorizontal && StringAlign.Contains("RIGHT", StringComparison.OrdinalIgnoreCase);

    public bool BottomVertical => StringAlign.Contains("BOTTOM", StringComparison.OrdinalIgnoreCase);

    public bool MiddleVertical =>
        !BottomVertical &&
        (StringAlign.Contains("MIDDLE", StringComparison.OrdinalIgnoreCase) ||
         StringAlign.Equals("LeftCenter", StringComparison.OrdinalIgnoreCase) ||
         StringAlign.Equals("RightCenter", StringComparison.OrdinalIgnoreCase) ||
         StringAlign.Equals("CenterCenter", StringComparison.OrdinalIgnoreCase));

    public TextAlignment EffectiveTextAlignment =>
        CenterHorizontal ? TextAlignment.Center : RightHorizontal ? TextAlignment.Right : TextAlignment.Left;

    // ---- Image rendering state ----

    public string ImagePath { get; private set; } = string.Empty;

    public string ImageTint { get; private set; } = string.Empty;

    public string ImageAlphaText { get; private set; } = string.Empty;

    public bool ImagePreserveAspectRatio { get; private set; } = true;

    // ---- Shape rendering state ----

    public IReadOnlyList<SkinShape> Shapes => _shapes;

    public double ShapeMinX => _shapeMinX;

    public double ShapeMinY => _shapeMinY;

    // ---- Option accessors ----

    public bool HasOption(string key) => _raw.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

    public string GetRaw(string key) => _raw.TryGetValue(key, out var value) ? value : string.Empty;

    public string GetOption(string key)
    {
        var raw = GetRaw(key);
        return raw.Length == 0 ? string.Empty : _runtime.Expand(raw).Trim();
    }

    public string GetExpandedRaw(string key)
    {
        var raw = GetRaw(key);
        return raw.Length == 0 ? string.Empty : _runtime.Expand(raw);
    }

    public bool GetBoolOption(string key)
    {
        var text = SkinDocument.StripQuotes(GetOption(key));
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return SkinValues.ParseDouble(text, _runtime.ResolveFormulaIdentifier, 0) != 0;
    }

    public double GetNumberOption(string key, double fallback)
    {
        var raw = GetRaw(key);
        if (raw.Length == 0)
        {
            return fallback;
        }

        return _runtime.EvaluateNumber(_runtime.Expand(raw), fallback);
    }

    public string GetAction(string optionName)
    {
        return _raw.TryGetValue(optionName, out var value) ? value : string.Empty;
    }

    internal void SetRawOption(string option, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            _raw.Remove(option);
        }
        else
        {
            _raw[option] = value;
        }

        _parsedShapesKey = null;
        _measureNamesKey = null;
        _spacingKey = null;
    }

    public void SetOption(string option, string value) => SetRawOption(option, value);

    // ---- Layout ----

    internal readonly record struct LayoutResult(MeterBox Box, bool IncludeBounds, double Left, double Top, double Width, double Height);

    internal LayoutResult PrepareLayout(MeterBox? previous)
    {
        var rawX = GetRaw("X");
        var rawY = GetRaw("Y");
        AnchorX = ResolveCoordinate(rawX, isX: true, previous);
        AnchorY = ResolveCoordinate(rawY, isX: false, previous);
        Hidden = GetBoolOption("Hidden");
        SolidColorText = GetOption("SolidColor");
        SolidColor2Text = GetOption("SolidColor2");
        GradientAngleValue = GetNumberOption("GradientAngle", 0);

        switch (Kind)
        {
            case SkinMeterKind.String:
                return PrepareStringLayout(previous);
            case SkinMeterKind.Image:
                return PrepareImageLayout(previous);
            case SkinMeterKind.Shape:
                return PrepareShapeLayout(previous);
            default:
                return PrepareUnsupportedLayout(previous);
        }
    }

    private LayoutResult PrepareStringLayout(MeterBox? previous)
    {
        ResolveStringProperties();

        var (measuredWidth, measuredHeight) = MeasureString(Text, FontFace, FontSizeDip, FontWeight, Italic);
        measuredWidth += (CharacterLeading + CharacterTrailing) * MaxLineLength(Text);

        var explicitWidth = GetOptionalPositive("W");
        var explicitHeight = GetOptionalPositive("H");
        HasExplicitWidth = explicitWidth > 0;
        HasExplicitHeight = explicitHeight > 0;

        var width = Hidden ? 0 : HasExplicitWidth ? explicitWidth : measuredWidth;
        var height = Hidden ? 0 : HasExplicitHeight ? explicitHeight : measuredHeight;

        double left;
        double top;
        if (CenterHorizontal)
        {
            left = AnchorX - width / 2.0;
        }
        else if (RightHorizontal)
        {
            left = AnchorX - width;
        }
        else
        {
            left = AnchorX;
        }

        if (BottomVertical)
        {
            top = AnchorY - height;
        }
        else if (MiddleVertical)
        {
            top = AnchorY - height / 2.0;
        }
        else
        {
            top = AnchorY;
        }

        Width = width;
        Height = height;
        _unshiftedX = left;
        _unshiftedY = top;
        var box = new MeterBox(AnchorX, AnchorY, width, height);
        return Hidden
            ? new LayoutResult(box, false, 0, 0, 0, 0)
            : new LayoutResult(box, true, left, top, width, height);
    }

    private void ResolveStringProperties()
    {
        var face = SkinDocument.StripQuotes(GetOption("FontFace"));
        FontFace = string.IsNullOrWhiteSpace(face) ? "Segoe UI" : face;

        var size = GetNumberOption("FontSize", 12);
        FontSize = size > 0 ? size : 12;

        FontWeight = 400;
        Italic = false;
        var style = SkinDocument.StripQuotes(GetOption("StringStyle"));
        if (style.Contains("Bold", StringComparison.OrdinalIgnoreCase))
        {
            FontWeight = 700;
        }

        if (style.Contains("Italic", StringComparison.OrdinalIgnoreCase))
        {
            Italic = true;
        }

        if (HasOption("FontWeight"))
        {
            var weight = GetNumberOption("FontWeight", FontWeight);
            if (weight >= 1 && weight <= 999)
            {
                FontWeight = (int)Math.Round(weight);
            }
        }

        var fontColor = SkinDocument.StripQuotes(GetOption("FontColor"));
        FontColorText = fontColor.Length == 0 ? "255,255,255,255" : fontColor;

        var align = SkinDocument.StripQuotes(GetOption("StringAlign"));
        StringAlign = align.Length == 0 ? "Left" : align;

        StringCase = SkinDocument.StripQuotes(GetOption("StringCase"));
        TextAngle = GetNumberOption("Angle", 0);

        AutoScale = false;
        AutoScaleIs1000 = false;
        if (HasOption("Autoscale"))
        {
            var rawAuto = _runtime.Expand(GetRaw("Autoscale")).Trim();
            var autoNumber = _runtime.EvaluateNumber(rawAuto, 0);
            AutoScale = Math.Abs(autoNumber) > 0.0001;
            AutoScaleIs1000 = autoNumber >= 2;
        }

        ScaleValue = GetNumberOption("Scale", 1.0);
        var scaleRaw = _runtime.Expand(GetRaw("Scale")).Trim().Trim('"');
        var scaleHasDecimal = scaleRaw.Contains('.') || scaleRaw.Contains(',');

        var decimals = -1;
        if (HasOption("NumOfDecimals"))
        {
            decimals = (int)Math.Round(GetNumberOption("NumOfDecimals", -1));
        }

        var percentual = HasOption("Percentual") && GetBoolOption("Percentual");

        UpdateCharacterSpacing();

        var templateRaw = GetRaw("Text");
        var template = templateRaw.Length > 0 ? _runtime.Expand(templateRaw) : string.Empty;
        template = SkinDocument.StripQuotes(template);

        var names = GetMeasureNames();
        if (templateRaw.Length == 0)
        {
            template = names.Count > 0 ? "%1" : string.Empty;
        }

        string text;
        if (names.Count > 0)
        {
            var values = new List<string>(names.Count);
            foreach (var name in names)
            {
                var measure = _runtime.GetMeasure(name);
                values.Add(measure == null
                    ? string.Empty
                    : measure.GetFormattedString(
                        AutoScale,
                        AutoScaleIs1000,
                        ScaleValue,
                        decimals,
                        percentual,
                        scaleHasDecimal));
            }

            text = PlaceholderPattern.Replace(template, match =>
            {
                if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
                    index >= 1 && index <= values.Count)
                {
                    return values[index - 1];
                }

                return string.Empty;
            });
        }
        else
        {
            text = PlaceholderPattern.Replace(template, string.Empty);
        }

        var prefix = SkinDocument.StripQuotes(GetOption("Prefix"));
        var postfix = SkinDocument.StripQuotes(GetOption("Postfix"));
        if (prefix.Length > 0)
        {
            text = prefix + text;
        }

        if (postfix.Length > 0)
        {
            text += postfix;
        }

        if (StringCase.Equals("Upper", StringComparison.OrdinalIgnoreCase))
        {
            text = text.ToUpperInvariant();
        }
        else if (StringCase.Equals("Lower", StringComparison.OrdinalIgnoreCase))
        {
            text = text.ToLowerInvariant();
        }
        else if (StringCase.Equals("Proper", StringComparison.OrdinalIgnoreCase))
        {
            text = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
        }

        Text = text;
    }

    private void UpdateCharacterSpacing()
    {
        var builder = new System.Text.StringBuilder();
        for (var i = 1; i <= 20; i++)
        {
            var suffix = i == 1 ? string.Empty : i.ToString(CultureInfo.InvariantCulture);
            var raw = GetRaw("InlineSetting" + suffix);
            if (raw.Length == 0)
            {
                if (i == 1)
                {
                    continue;
                }

                break;
            }

            builder.Append(raw).Append('\u0001');
        }

        var key = builder.ToString();
        if (string.Equals(key, _spacingKey, StringComparison.Ordinal))
        {
            return;
        }

        _spacingKey = key;
        _characterLeading = 0;
        _characterTrailing = 0;

        for (var i = 1; i <= 20; i++)
        {
            var suffix = i == 1 ? string.Empty : i.ToString(CultureInfo.InvariantCulture);
            var raw = GetRaw("InlineSetting" + suffix);
            if (raw.Length == 0)
            {
                if (i == 1)
                {
                    continue;
                }

                break;
            }

            var expanded = _runtime.Expand(raw).Trim();
            var parts = expanded.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 3 || !parts[0].Equals("CharacterSpacing", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var leading))
            {
                _characterLeading = leading;
            }

            if (double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var trailing))
            {
                _characterTrailing = trailing;
            }

            break;
        }
    }

    private List<string> GetMeasureNames()
    {
        var key = string.Join("\u0001", _raw.Where(pair => MeasureNameOptionPattern.IsMatch(pair.Key))
            .Select(pair => pair.Key + "=" + pair.Value));
        if (string.Equals(key, _measureNamesKey, StringComparison.Ordinal) && _measureNames != null)
        {
            return _measureNames;
        }

        _measureNamesKey = key;
        var found = new List<(int Order, int Sequence, string Name)>();
        var sequence = 0;
        foreach (var (optionKey, value) in _raw)
        {
            var match = MeasureNameOptionPattern.Match(optionKey);
            if (!match.Success)
            {
                continue;
            }

            var order = 1;
            if (match.Groups[1].Value.Length > 0 &&
                int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                order = parsed;
            }

            foreach (var part in _runtime.Expand(value).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var cleaned = SkinDocument.StripQuotes(part);
                if (cleaned.Length > 0)
                {
                    found.Add((order, sequence++, cleaned));
                }
            }
        }

        found.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Sequence.CompareTo(b.Sequence));
        _measureNames = found.Select(item => item.Name).ToList();
        return _measureNames;
    }

    private LayoutResult PrepareImageLayout(MeterBox? previous)
    {
        var imagePath = ResolveImagePath();
        ImagePath = imagePath;
        ImageTint = SkinDocument.StripQuotes(GetOption("ImageTint"));
        ImageAlphaText = SkinDocument.StripQuotes(GetOption("ImageAlpha"));
        ImagePreserveAspectRatio = !HasOption("PreserveAspectRatio") || GetBoolOption("PreserveAspectRatio");

        SkinImageInfo.TryGetSize(imagePath, out var naturalWidth, out var naturalHeight);
        if (naturalWidth <= 0 || naturalHeight <= 0)
        {
            naturalWidth = 100;
            naturalHeight = 100;
        }

        var explicitWidth = GetOptionalPositive("W");
        var explicitHeight = GetOptionalPositive("H");
        HasExplicitWidth = explicitWidth > 0;
        HasExplicitHeight = explicitHeight > 0;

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
            height = ImagePreserveAspectRatio ? explicitWidth * naturalHeight / naturalWidth : naturalHeight;
        }
        else if (explicitHeight > 0)
        {
            height = explicitHeight;
            width = ImagePreserveAspectRatio ? explicitHeight * naturalWidth / naturalHeight : naturalWidth;
        }
        else
        {
            width = naturalWidth;
            height = naturalHeight;
        }

        if (Hidden)
        {
            width = 0;
            height = 0;
        }

        Width = width;
        Height = height;
        _unshiftedX = AnchorX;
        _unshiftedY = AnchorY;
        var box = new MeterBox(AnchorX, AnchorY, width, height);
        return Hidden
            ? new LayoutResult(box, false, 0, 0, 0, 0)
            : new LayoutResult(box, true, AnchorX, AnchorY, width, height);
    }

    private string ResolveImagePath()
    {
        var imageName = SkinDocument.StripQuotes(GetOption("ImageName"));
        if (imageName.Length == 0)
        {
            var pathOption = SkinDocument.StripQuotes(GetOption("Path"));
            if (pathOption.Length > 0)
            {
                var names = GetMeasureNames();
                if (names.Count > 0)
                {
                    var value = _runtime.GetMeasure(names[0])?.GetSectionString().Trim() ?? string.Empty;
                    if (IsSafeFileToken(value))
                    {
                        var folder = _runtime.ResolveSkinPath(pathOption);
                        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".ico" })
                        {
                            var candidate = Path.Combine(folder, value + extension);
                            if (File.Exists(candidate))
                            {
                                imageName = candidate;
                                break;
                            }
                        }
                    }
                }
            }
        }

        if (imageName.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            var resolved = imageName.Trim();
            var candidate = Path.IsPathRooted(resolved)
                ? resolved
                : Path.Combine(_runtime.Document.SkinDirectory, resolved);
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
        if (value.Length == 0 || value.Length > 96)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!((char.IsLetterOrDigit(ch) && ch < 128) || ch == '_' || ch == '-' || ch == ' '))
            {
                return false;
            }
        }

        return true;
    }

    private LayoutResult PrepareShapeLayout(MeterBox? previous)
    {
        EnsureShapes();
        var width = Math.Max(0, _shapeMaxX - _shapeMinX);
        var height = Math.Max(0, _shapeMaxY - _shapeMinY);
        var visibleLeft = AnchorX + _shapeMinX;
        var visibleTop = AnchorY + _shapeMinY;

        if (Hidden)
        {
            Width = 0;
            Height = 0;
            _unshiftedX = AnchorX;
            _unshiftedY = AnchorY;
            return new LayoutResult(new MeterBox(AnchorX, AnchorY, 0, 0), false, 0, 0, 0, 0);
        }

        Width = width;
        Height = height;
        _unshiftedX = visibleLeft;
        _unshiftedY = visibleTop;
        var box = new MeterBox(
            AnchorX,
            AnchorY,
            _shapes.Count == 0 ? 0 : Math.Max(0, _shapeMaxX),
            _shapes.Count == 0 ? 0 : Math.Max(0, _shapeMaxY));
        return new LayoutResult(box, true, visibleLeft, visibleTop, width, height);
    }

    private LayoutResult PrepareUnsupportedLayout(MeterBox? previous)
    {
        var width = Hidden ? 0 : GetOptionalPositive("W");
        var height = Hidden ? 0 : GetOptionalPositive("H");
        Width = width;
        Height = height;
        _unshiftedX = AnchorX;
        _unshiftedY = AnchorY;
        return new LayoutResult(new MeterBox(AnchorX, AnchorY, width, height), false, 0, 0, 0, 0);
    }

    internal void ApplyOffset(double dx, double dy)
    {
        X = _unshiftedX + dx;
        Y = _unshiftedY + dy;
    }

    private double ResolveCoordinate(string? raw, bool isX, MeterBox? previous)
    {
        if (raw == null)
        {
            return 0;
        }

        var text = _runtime.Expand(raw).Trim();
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

        var offset = text.Length == 0 ? 0 : _runtime.EvaluateNumber(text, 0);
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

    private double GetOptionalPositive(string key)
    {
        var raw = GetRaw(key);
        if (raw.Length == 0)
        {
            return 0;
        }

        var value = _runtime.EvaluateNumber(_runtime.Expand(raw), 0);
        return value > 0 ? value : 0;
    }

    private static int MaxLineLength(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var max = 0;
        foreach (var line in lines)
        {
            if (line.Length > max)
            {
                max = line.Length;
            }
        }

        return max;
    }

    // ---- Shape parsing ----

    private void EnsureShapes()
    {
        var keyBuilder = new System.Text.StringBuilder();
        foreach (var (optionKey, value) in _raw)
        {
            if (ShapeOptionPattern.IsMatch(optionKey))
            {
                keyBuilder.Append(optionKey).Append('=').Append(value).Append('\u0001');
            }
        }

        var key = keyBuilder.ToString();
        if (string.Equals(key, _parsedShapesKey, StringComparison.Ordinal))
        {
            return;
        }

        _parsedShapesKey = key;
        var ordered = new List<(int Order, int Sequence, string OptionKey, string Raw)>();
        var sequence = 0;
        foreach (var (optionKey, value) in _raw)
        {
            var match = ShapeOptionPattern.Match(optionKey);
            if (!match.Success)
            {
                continue;
            }

            var order = 1;
            if (match.Groups[1].Value.Length > 0 &&
                int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                order = parsed;
            }

            ordered.Add((order, sequence++, optionKey, value));
        }

        ordered.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Sequence.CompareTo(b.Sequence));
        var shapes = new List<SkinShape>();
        foreach (var item in ordered)
        {
            var shape = ParseShape(_runtime.Expand(item.Raw), 0);
            if (shape != null)
            {
                shapes.Add(shape);
            }
        }

        _shapes = shapes;
        if (shapes.Count == 0)
        {
            _shapeMinX = _shapeMinY = _shapeMaxX = _shapeMaxY = 0;
            return;
        }

        _shapeMinX = shapes.Min(s => Math.Min(s.X, s.X + s.Width));
        _shapeMinY = shapes.Min(s => Math.Min(s.Y, s.Y + s.Height));
        _shapeMaxX = shapes.Max(s => Math.Max(s.X, s.X + s.Width));
        _shapeMaxY = shapes.Max(s => Math.Max(s.Y, s.Y + s.Height));
    }

    private SkinShape? ParseShape(string raw, int depth)
    {
        if (string.IsNullOrWhiteSpace(raw) || depth > 4)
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
            .Select(token => _runtime.EvaluateNumber(token.Trim(), 0))
            .ToList();

        var fill = "255,255,255,255";
        var stroke = "0,0,0,255";
        var strokeWidth = 1.0;
        var strokeDashed = false;
        var offsetX = 0.0;
        var offsetY = 0.0;
        var rotation = 0.0;
        IReadOnlyList<SkinShapeGradientStop>? fillGradient = null;
        var fillGradientAngle = 0.0;
        IReadOnlyList<SkinShapeGradientStop>? strokeGradient = null;
        var strokeGradientAngle = 0.0;

        void ApplyModifier(string modifier)
        {
            modifier = modifier.Trim();
            if (modifier.Length == 0)
            {
                return;
            }

            if (StartsWithWord(modifier, "Fill", out var fillRest))
            {
                if (StartsWithWord(fillRest, "Color", out var colorRest))
                {
                    fill = colorRest.Trim();
                    fillGradient = null;
                }
                else if (StartsWithWord(fillRest, "LinearGradient", out var gradientRest))
                {
                    fill = string.Empty;
                    ParseGradient(gradientRest.Trim(), out fillGradientAngle, out fillGradient);
                }
                else
                {
                    fill = string.Empty;
                    fillGradient = null;
                }
            }
            else if (StartsWithWord(modifier, "StrokeWidth", out var widthRest))
            {
                strokeWidth = Math.Max(0, _runtime.EvaluateNumber(widthRest.Trim(), 1));
            }
            else if (StartsWithWord(modifier, "StrokeDashed", out _))
            {
                strokeDashed = true;
            }
            else if (StartsWithWord(modifier, "Stroke", out var strokeRest))
            {
                if (StartsWithWord(strokeRest, "Color", out var strokeColorRest))
                {
                    stroke = strokeColorRest.Trim();
                    strokeGradient = null;
                }
                else if (StartsWithWord(strokeRest, "LinearGradient", out var gradientRest))
                {
                    stroke = string.Empty;
                    ParseGradient(gradientRest.Trim(), out strokeGradientAngle, out strokeGradient);
                }
                else
                {
                    stroke = string.Empty;
                    strokeGradient = null;
                }
            }
            else if (StartsWithWord(modifier, "Offset", out var offsetRest))
            {
                var parts = offsetRest.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length >= 2)
                {
                    offsetX += _runtime.EvaluateNumber(parts[0], 0);
                    offsetY += _runtime.EvaluateNumber(parts[1], 0);
                }
            }
            else if (StartsWithWord(modifier, "Rotate", out var rotateRest))
            {
                rotation += _runtime.EvaluateNumber(rotateRest.Trim(), 0);
            }
            else if (StartsWithWord(modifier, "Extend", out var extendRest))
            {
                var name = extendRest.Trim();
                var extended = ResolveShapeOption(name);
                if (extended.Length > 0 && !extended.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var segment in SplitTopLevel(_runtime.Expand(extended), '|'))
                    {
                        ApplyModifier(segment);
                    }
                }
            }
        }

        foreach (var segment in segments.Skip(1))
        {
            ApplyModifier(segment);
        }

        if (type == "rectangle" && args.Count >= 4)
        {
            var radiusX = args.Count > 4 ? Math.Max(0, args[4]) : 0;
            var radiusY = args.Count > 5 ? Math.Max(0, args[5]) : radiusX;
            return new SkinShape
            {
                Kind = SkinShapeKind.Rectangle,
                X = args[0] + offsetX,
                Y = args[1] + offsetY,
                Width = args[2],
                Height = args[3],
                RadiusX = radiusX,
                RadiusY = radiusY,
                FillColor = fill,
                StrokeColor = stroke,
                StrokeWidth = strokeWidth,
                StrokeDashed = strokeDashed,
                Rotation = rotation,
                FillGradient = fillGradient,
                FillGradientAngle = fillGradientAngle,
                StrokeGradient = strokeGradient,
                StrokeGradientAngle = strokeGradientAngle
            };
        }

        if (type == "ellipse" && args.Count >= 3)
        {
            var radiusX = Math.Max(0, args[2]);
            var radiusY = args.Count > 3 ? Math.Max(0, args[3]) : radiusX;
            return new SkinShape
            {
                Kind = SkinShapeKind.Ellipse,
                X = args[0] - radiusX + offsetX,
                Y = args[1] - radiusY + offsetY,
                Width = radiusX * 2,
                Height = radiusY * 2,
                FillColor = fill,
                StrokeColor = stroke,
                StrokeWidth = strokeWidth,
                StrokeDashed = strokeDashed,
                Rotation = rotation,
                FillGradient = fillGradient,
                FillGradientAngle = fillGradientAngle,
                StrokeGradient = strokeGradient,
                StrokeGradientAngle = strokeGradientAngle
            };
        }

        if (type == "line" && args.Count >= 4)
        {
            return new SkinShape
            {
                Kind = SkinShapeKind.Line,
                X = args[0] + offsetX,
                Y = args[1] + offsetY,
                Width = args[2] - args[0],
                Height = args[3] - args[1],
                FillColor = string.Empty,
                StrokeColor = stroke,
                StrokeWidth = strokeWidth,
                StrokeDashed = strokeDashed,
                Rotation = rotation,
                StrokeGradient = strokeGradient,
                StrokeGradientAngle = strokeGradientAngle
            };
        }

        return null;
    }

    private string ResolveShapeOption(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        if (_raw.TryGetValue(name, out var local))
        {
            return local;
        }

        if (_runtime.TryGetVariable(name, out var variable))
        {
            return variable;
        }

        return string.Empty;
    }

    private void ParseGradient(string spec, out double angle, out IReadOnlyList<SkinShapeGradientStop>? stops)
    {
        angle = 0;
        stops = null;
        if (spec.Length == 0)
        {
            return;
        }

        var resolved = ResolveShapeOption(spec);
        if (resolved.Length == 0)
        {
            resolved = spec;
        }

        resolved = _runtime.Expand(resolved);
        var parts = SplitTopLevel(resolved, '|');
        if (parts.Count < 2)
        {
            return;
        }

        angle = _runtime.EvaluateNumber(parts[0].Trim(), 0);
        var list = new List<SkinShapeGradientStop>();
        for (var i = 1; i < parts.Count; i++)
        {
            var stopParts = parts[i].Split(';', StringSplitOptions.TrimEntries);
            if (stopParts.Length < 2)
            {
                continue;
            }

            var color = SkinColors.Parse(stopParts[0], Colors.Transparent);
            var position = _runtime.EvaluateNumber(stopParts[1], 0);
            list.Add(new SkinShapeGradientStop
            {
                Color = color,
                Offset = Math.Clamp(position, 0, 1)
            });
        }

        if (list.Count >= 2)
        {
            stops = list;
        }
    }

    private static bool StartsWithWord(string text, string word, out string rest)
    {
        if (text.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == word.Length || char.IsWhiteSpace(text[word.Length])))
        {
            rest = text.Length == word.Length ? string.Empty : text[word.Length..].Trim();
            return true;
        }

        rest = string.Empty;
        return false;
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

    // ---- Text measuring ----

    private (double Width, double Height) MeasureString(string text, string fontFace, double fontSizeDip, int fontWeight, bool italic)
    {
        try
        {
            var family = SkinFontResolver.Resolve(fontFace, _runtime.FontsDirectory);
            var typeface = new Typeface(
                family,
                italic ? FontStyles.Italic : FontStyles.Normal,
                System.Windows.FontWeight.FromOpenTypeWeight(Math.Clamp(fontWeight, 1, 999)),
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

    internal Typeface CreateTypeface()
    {
        var family = SkinFontResolver.Resolve(FontFace, _runtime.FontsDirectory);
        return new Typeface(
            family,
            Italic ? FontStyles.Italic : FontStyles.Normal,
            System.Windows.FontWeight.FromOpenTypeWeight(Math.Clamp(FontWeight, 1, 999)),
            FontStretches.Normal);
    }

    internal static double MeasureFormattedLine(FormattedText formatted, string line, double leading, double trailing)
    {
        if (line.Length == 0)
        {
            return 0;
        }

        return formatted.WidthIncludingTrailingWhitespace + (leading + trailing) * line.Length;
    }
}

/// <summary>
/// Caches image dimensions so skins updating many times per second do not
/// re-decode image headers on every layout pass.
/// </summary>
internal static class SkinImageInfo
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Stamp, int Width, int Height)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGetSize(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return false;
        }

        long stamp;
        try
        {
            var info = new FileInfo(path);
            stamp = info.Length ^ info.LastWriteTimeUtc.Ticks;
        }
        catch
        {
            return false;
        }

        if (Cache.TryGetValue(path, out var cached) && cached.Stamp == stamp)
        {
            width = cached.Width;
            height = cached.Height;
            return width > 0 && height > 0;
        }

        try
        {
            using var stream = File.OpenRead(path);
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
            }
        }
        catch
        {
            width = 0;
            height = 0;
        }

        Cache[path] = (stamp, width, height);
        return width > 0 && height > 0;
    }
}
