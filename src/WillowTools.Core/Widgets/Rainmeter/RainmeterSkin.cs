using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;

namespace WillowTools.Core.Widgets.Rainmeter;

/// <summary>
/// A deliberately small Rainmeter .ini reader. It renders String meters and
/// Time/CPU/Memory/String measures, which covers a large share of simple skins.
/// More advanced meters (images, shapes, histograms, plugins) are future work.
/// </summary>
public sealed class RainmeterSkin
{
    private static readonly Regex VariablePattern = new("#([^#]+)#", RegexOptions.Compiled);

    private readonly Dictionary<string, Dictionary<string, string>> _sections;
    private readonly Dictionary<string, string> _variables;

    private RainmeterSkin(
        string name,
        string author,
        Dictionary<string, Dictionary<string, string>> sections,
        Dictionary<string, string> variables)
    {
        Name = name;
        Author = author;
        _sections = sections;
        _variables = variables;

        Measures = BuildMeasures();
        Meters = BuildMeters();
    }

    public string Name { get; }

    public string Author { get; }

    public IReadOnlyDictionary<string, RainmeterMeasure> Measures { get; }

    public IReadOnlyList<RainmeterMeter> Meters { get; }

    public double RecommendedWidth => Meters.Count == 0 ? 320 : Math.Max(240, Meters.Max(m => m.X + m.Width) + 16);

    public double RecommendedHeight => Meters.Count == 0
        ? 160
        : Math.Max(120, Meters.Max(m =>
        {
            // Rainmeter skins often omit H; fall back to an estimate based on
            // the font size so the last line is not clipped.
            var meterHeight = m.Height > 0 ? m.Height : m.FontSize * 1.9;
            return m.Y + meterHeight;
        }) + 10);

    public static RainmeterSkin Load(string path)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;

        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var sectionName = line[1..^1].Trim();
                if (!sections.TryGetValue(sectionName, out current))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections[sectionName] = current;
                }

                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0 || current == null)
            {
                continue;
            }

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            current[key] = value;
        }

        var variables = sections.TryGetValue("Variables", out var variableSection)
            ? new Dictionary<string, string>(variableSection, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var name = "Rainmeter skin";
        var author = string.Empty;
        if (sections.TryGetValue("Metadata", out var metadata))
        {
            metadata.TryGetValue("Name", out name);
            metadata.TryGetValue("Author", out author);
            name ??= "Rainmeter skin";
            author ??= string.Empty;
        }

        return new RainmeterSkin(name.Trim(), author.Trim(), sections, variables);
    }

    public string ResolveVariables(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        for (var i = 0; i < 6; i++)
        {
            var replaced = VariablePattern.Replace(input, match =>
                _variables.TryGetValue(match.Groups[1].Value, out var value) ? value : match.Value);

            if (replaced == input)
            {
                break;
            }

            input = replaced;
        }

        return input;
    }

    public string EvaluateMeasure(string sectionName)
    {
        if (!Measures.TryGetValue(sectionName, out var measure))
        {
            return string.Empty;
        }

        return measure.Evaluate();
    }

    private Dictionary<string, RainmeterMeasure> BuildMeasures()
    {
        var result = new Dictionary<string, RainmeterMeasure>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sectionName, values) in _sections)
        {
            if (!values.TryGetValue("Measure", out var type))
            {
                continue;
            }

            values.TryGetValue("Format", out var format);
            values.TryGetValue("String", out var text);
            values.TryGetValue("RegExpSubstitute", out _);
            values.TryGetValue("Substitute", out var substitute);

            result[sectionName] = new RainmeterMeasure(
                sectionName,
                type,
                ResolveVariables(format ?? string.Empty),
                ResolveVariables(text ?? string.Empty),
                substitute ?? string.Empty);
        }

        return result;
    }

    private List<RainmeterMeter> BuildMeters()
    {
        var result = new List<RainmeterMeter>();

        foreach (var (sectionName, values) in _sections)
        {
            if (!values.TryGetValue("Meter", out var type) ||
                !type.Equals("String", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            values.TryGetValue("X", out var xText);
            values.TryGetValue("Y", out var yText);
            values.TryGetValue("W", out var widthText);
            values.TryGetValue("H", out var heightText);
            values.TryGetValue("Text", out var text);
            values.TryGetValue("MeasureName", out var measureName);
            values.TryGetValue("FontFace", out var fontFace);
            values.TryGetValue("FontSize", out var fontSizeText);
            values.TryGetValue("FontColor", out var fontColor);
            values.TryGetValue("SolidColor", out var solidColor);
            values.TryGetValue("StringAlign", out var stringAlign);
            values.TryGetValue("StringStyle", out var stringStyle);
            values.TryGetValue("TextAlign", out var textAlign);

            var x = ParseDouble(xText);
            var y = ParseDouble(yText);
            var width = ParseDouble(widthText);
            var fontSize = ParseDouble(fontSizeText, 12);

            var meter = new RainmeterMeter(
                sectionName,
                ResolveVariables(text ?? string.Empty),
                ResolveVariables(measureName ?? string.Empty),
                ResolveVariables(fontFace ?? "Segoe UI"),
                fontSize,
                ResolveVariables(fontColor ?? "255,255,255,255"),
                ResolveVariables(solidColor ?? string.Empty),
                ResolveVariables(stringAlign ?? "LEFT"),
                ResolveVariables(textAlign ?? "LEFT"),
                stringStyle?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true,
                x,
                y,
                width,
                ParseDouble(heightText, 0),
                this);

            result.Add(meter);
        }

        return result;
    }

    public static double ParseDouble(string? text, double fallback = 0)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var cleaned = text.Trim();
        if (cleaned.StartsWith('('))
        {
            cleaned = cleaned.TrimStart('(').TrimEnd(')');
        }

        // Rainmeter coordinates can contain expressions; take the first number.
        var match = Regex.Match(cleaned, @"-?\d+(\.\d+)?");
        return match.Success && double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public static MediaColor ParseColor(string text, MediaColor fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 3 or 4 &&
            byte.TryParse(parts[0], out var r) &&
            byte.TryParse(parts[1], out var g) &&
            byte.TryParse(parts[2], out var b))
        {
            var a = (byte)255;
            if (parts.Length == 4)
            {
                byte.TryParse(parts[3], out a);
            }

            return MediaColor.FromArgb(a, r, g, b);
        }

        if (text.StartsWith('#'))
        {
            try
            {
                return (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(text);
            }
            catch
            {
                return fallback;
            }
        }

        return fallback;
    }
}

public sealed class RainmeterMeasure
{
    private readonly string _substitute;

    public RainmeterMeasure(string name, string type, string format, string stringValue, string substitute)
    {
        Name = name;
        Type = type;
        Format = format;
        StringValue = stringValue;
        _substitute = substitute;
    }

    public string Name { get; }

    public string Type { get; }

    public string Format { get; }

    public string StringValue { get; }

    public string Evaluate()
    {
        var value = Type.ToLowerInvariant() switch
        {
            "time" => DateTime.Now.ToString(ConvertTimeFormat(string.IsNullOrWhiteSpace(Format) ? "%H:%M" : Format)),
            "cpu" => $"{SystemMetrics.GetCpuPercent():0}",
            "memory" => $"{SystemMetrics.GetMemoryUsedGb():0}",
            "string" => StringValue,
            "calc" => StringValue,
            _ => "—"
        };

        if (!string.IsNullOrEmpty(_substitute))
        {
            foreach (var pair in _substitute.Split(',', StringSplitOptions.TrimEntries))
            {
                var split = pair.Split(':', 2);
                if (split.Length == 2)
                {
                    value = value.Replace(split[0], split[1], StringComparison.Ordinal);
                }
            }
        }

        return value;
    }

    private static string ConvertTimeFormat(string format)
    {
        return format
            .Replace("%#H", "H", StringComparison.Ordinal)
            .Replace("%#M", "m", StringComparison.Ordinal)
            .Replace("%#S", "s", StringComparison.Ordinal)
            .Replace("%H", "HH", StringComparison.Ordinal)
            .Replace("%M", "mm", StringComparison.Ordinal)
            .Replace("%S", "ss", StringComparison.Ordinal)
            .Replace("%d", "dd", StringComparison.Ordinal)
            .Replace("%m", "MM", StringComparison.Ordinal)
            .Replace("%Y", "yyyy", StringComparison.Ordinal)
            .Replace("%y", "yy", StringComparison.Ordinal)
            .Replace("%A", "dddd", StringComparison.Ordinal)
            .Replace("%a", "ddd", StringComparison.Ordinal)
            .Replace("%B", "MMMM", StringComparison.Ordinal)
            .Replace("%b", "MMM", StringComparison.Ordinal)
            .Replace("%p", "tt", StringComparison.Ordinal)
            .Replace("%I", "hh", StringComparison.Ordinal);
    }
}

public sealed class RainmeterMeter
{
    private readonly RainmeterSkin _skin;

    public RainmeterMeter(
        string section,
        string text,
        string measureName,
        string fontFace,
        double fontSize,
        string fontColor,
        string solidColor,
        string stringAlign,
        string textAlign,
        bool bold,
        double x,
        double y,
        double width,
        double height,
        RainmeterSkin skin)
    {
        Section = section;
        Text = text;
        MeasureName = measureName;
        FontFace = fontFace;
        FontSize = fontSize;
        FontColor = fontColor;
        SolidColor = solidColor;
        StringAlign = stringAlign;
        TextAlign = textAlign;
        Bold = bold;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        _skin = skin;
    }

    public string Section { get; }

    public string Text { get; }

    public string MeasureName { get; }

    public string FontFace { get; }

    public double FontSize { get; }

    public string FontColor { get; }

    public string SolidColor { get; }

    public string StringAlign { get; }

    public string TextAlign { get; }

    public bool Bold { get; }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    public bool IsDynamic => MeasureName.Split(',', StringSplitOptions.TrimEntries)
        .Select(name => _skin.Measures.TryGetValue(name, out var measure) ? measure : null)
        .Any(measure => measure != null && !measure.Type.Equals("String", StringComparison.OrdinalIgnoreCase));

    public string ResolveText()
    {
        var measureNames = MeasureName.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var values = measureNames.Select(_skin.EvaluateMeasure).ToList();

        var text = Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return values.FirstOrDefault() ?? string.Empty;
        }

        for (var i = 0; i < values.Count; i++)
        {
            text = text.Replace($"%{i + 1}", values[i], StringComparison.Ordinal);
        }

        // A lone %1 in Text can reference the first measure even if no MeasureName
        // was provided explicitly.
        if (text.Contains("%1", StringComparison.Ordinal) && values.Count == 0)
        {
            text = text.Replace("%1", string.Empty, StringComparison.Ordinal);
        }

        return text;
    }
}
