using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;

namespace WillowTools.Core.Widgets.Rainmeter;

public enum RainmeterMeterKind
{
    String,
    Image,
    Shape
}

public enum RainmeterShapeKind
{
    Rectangle,
    Ellipse,
    Line
}

public sealed class RainmeterShape
{
    public RainmeterShapeKind Kind { get; init; }

    /// <summary>Shape bounds relative to the meter origin.</summary>
    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public double RadiusX { get; init; }

    public double RadiusY { get; init; }

    public string FillColor { get; init; } = string.Empty;

    public string StrokeColor { get; init; } = string.Empty;

    public double StrokeWidth { get; init; }
}

public sealed class RainmeterMeter
{
    private static readonly Regex LeftoverPlaceholderPattern = new(@"%\d+", RegexOptions.Compiled);
    private readonly RainmeterSkin _skin;

    public RainmeterMeter(
        RainmeterSkin skin,
        string section,
        RainmeterMeterKind kind,
        string text,
        IReadOnlyList<string> measureNames,
        string fontFace,
        double fontSize,
        string fontColor,
        string solidColor,
        string stringAlign,
        string stringCase,
        int fontWeight,
        bool italic,
        bool autoScale,
        double x,
        double y,
        double width,
        double height,
        bool hasExplicitWidth,
        bool hasExplicitHeight,
        bool hidden,
        string imagePath,
        string imageTint,
        IReadOnlyList<RainmeterShape> shapes)
    {
        _skin = skin;
        Section = section;
        Kind = kind;
        Text = text;
        MeasureNames = measureNames;
        FontFace = fontFace;
        FontSize = fontSize;
        FontColor = fontColor;
        SolidColor = solidColor;
        StringAlign = stringAlign;
        StringCase = stringCase;
        FontWeight = fontWeight;
        Italic = italic;
        AutoScale = autoScale;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        HasExplicitWidth = hasExplicitWidth;
        HasExplicitHeight = hasExplicitHeight;
        Hidden = hidden;
        ImagePath = imagePath;
        ImageTint = imageTint;
        Shapes = shapes;
    }

    public string Section { get; }

    public RainmeterMeterKind Kind { get; }

    /// <summary>String meter text template (variable references already expanded).</summary>
    public string Text { get; }

    public IReadOnlyList<string> MeasureNames { get; }

    public string FontFace { get; }

    public double FontSize { get; }

    public double FontSizeDip => Math.Max(6, FontSize * 96.0 / 72.0);

    public string FontColor { get; }

    public string SolidColor { get; }

    public string StringAlign { get; }

    public string StringCase { get; }

    public int FontWeight { get; }

    public bool Italic { get; }

    public bool AutoScale { get; }

    /// <summary>Final visual bounds relative to the normalized skin surface.</summary>
    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    public bool HasExplicitWidth { get; }

    public bool HasExplicitHeight { get; }

    public bool Hidden { get; }

    public string ImagePath { get; }

    public string ImageTint { get; }

    public IReadOnlyList<RainmeterShape> Shapes { get; }

    public TextAlignment EffectiveTextAlignment
    {
        get
        {
            var align = StringAlign.ToUpperInvariant();
            if (align.Contains("CENTER"))
            {
                return TextAlignment.Center;
            }

            return align.Contains("RIGHT") ? TextAlignment.Right : TextAlignment.Left;
        }
    }

    public bool IsDynamic
    {
        get
        {
            foreach (var name in MeasureNames)
            {
                if (_skin.MeasureIsDynamic(name))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal RainmeterMeter Shifted(double dx, double dy) => new(
        _skin,
        Section,
        Kind,
        Text,
        MeasureNames,
        FontFace,
        FontSize,
        FontColor,
        SolidColor,
        StringAlign,
        StringCase,
        FontWeight,
        Italic,
        AutoScale,
        X + dx,
        Y + dy,
        Width,
        Height,
        HasExplicitWidth,
        HasExplicitHeight,
        Hidden,
        ImagePath,
        ImageTint,
        Shapes);

    public string ResolveText()
    {
        var text = _skin.ResolveSectionReferences(Text);
        if (MeasureNames.Count > 0)
        {
            for (var i = 0; i < MeasureNames.Count; i++)
            {
                var value = _skin.EvaluateMeasure(MeasureNames[i]);
                if (AutoScale && TryParseNumber(value, out var number) && Math.Abs(number) >= 1)
                {
                    value = FormatAutoScale(number);
                }

                text = text.Replace($"%{i + 1}", value, StringComparison.Ordinal);
            }
        }

        text = LeftoverPlaceholderPattern.Replace(text, string.Empty);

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

        return text;
    }

    private static bool TryParseNumber(string value, out double number)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return true;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out number);
    }

    private static string FormatAutoScale(double value)
    {
        var abs = Math.Abs(value);
        double divisor;
        string suffix;
        if (abs >= 1e12)
        {
            divisor = 1e12;
            suffix = "T";
        }
        else if (abs >= 1e9)
        {
            divisor = 1e9;
            suffix = "G";
        }
        else if (abs >= 1e6)
        {
            divisor = 1e6;
            suffix = "M";
        }
        else if (abs >= 1e3)
        {
            divisor = 1e3;
            suffix = "K";
        }
        else
        {
            return value.ToString(abs >= 10 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
        }

        var scaled = value / divisor;
        var format = Math.Abs(scaled) >= 100 ? "0" : Math.Abs(scaled) >= 10 ? "0.#" : "0.##";
        return scaled.ToString(format, CultureInfo.InvariantCulture) + suffix;
    }
}
