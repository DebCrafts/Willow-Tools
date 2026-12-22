using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;

namespace WillowTools.Core.Widgets.Rainmeter;

/// <summary>
/// A compact Rainmeter skin reader and layout engine. It supports variables
/// with @include files, String/Image/Shape meters, and Time, CPU, Memory,
/// String, Calc, RecycleManager, NowPlaying and WebParser measures.
/// </summary>
public sealed partial class RainmeterSkin
{
    private static readonly Regex VariablePattern = new("#([^#]+)#", RegexOptions.Compiled);
    private static readonly Regex IncludePattern = new(@"^@include\d*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SectionReferencePattern = new(@"\[([^\[\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex FirstNumberPattern = new(@"-?\d+(\.\d+)?", RegexOptions.Compiled);

    private readonly Dictionary<string, Dictionary<string, string>> _sections;
    private readonly List<string> _sectionOrder;
    private readonly Dictionary<string, string> _variables;
    private readonly string _skinDirectory;
    private readonly string _resourcesDirectory;
    private readonly string _fontsDirectory;

    private RainmeterSkin(
        string fullPath,
        string name,
        string author,
        string information,
        Dictionary<string, Dictionary<string, string>> sections,
        List<string> sectionOrder,
        Dictionary<string, string> variables,
        string skinDirectory,
        string resourcesDirectory)
    {
        SkinPath = fullPath;
        Name = name;
        Author = author;
        Information = information;
        _sections = sections;
        _sectionOrder = sectionOrder;
        _variables = variables;
        _skinDirectory = skinDirectory;
        _resourcesDirectory = resourcesDirectory;
        _fontsDirectory = Path.Combine(resourcesDirectory, "Fonts");

        Measures = BuildMeasures();
        var layout = BuildMeters();
        Meters = layout.Meters;
        RecommendedWidth = layout.Width;
        RecommendedHeight = layout.Height;
    }

    public string Name { get; }

    public string Author { get; }

    public string Information { get; }

    public string SkinPath { get; }

    public string DirectoryPath => _skinDirectory;

    public string ResourcesPath => _resourcesDirectory;

    public string? FontsDirectory => Directory.Exists(_fontsDirectory) ? _fontsDirectory : null;

    public IReadOnlyDictionary<string, RainmeterMeasure> Measures { get; }

    public IReadOnlyList<RainmeterMeter> Meters { get; }

    public double RecommendedWidth { get; }

    public double RecommendedHeight { get; }

    public static RainmeterSkin Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("Rainmeter skin file was not found.", path);
        }

        var fullPath = Path.GetFullPath(path);
        var skinDirectory = Path.GetDirectoryName(fullPath)!;
        var resourcesDirectory = FindResourcesDirectory(skinDirectory);

        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var sectionOrder = new List<string>();
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string ResolveInProgress(string input) =>
            ResolveVariablesWith(input, variables, resourcesDirectory);

        Dictionary<string, string> EnsureSection(string name)
        {
            if (!sections.TryGetValue(name, out var dictionary))
            {
                dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sections[name] = dictionary;
                sectionOrder.Add(name);
            }

            return dictionary;
        }

        void ParseFile(string filePath, int depth)
        {
            if (depth > 8)
            {
                return;
            }

            var full = Path.GetFullPath(filePath);
            if (!visited.Add(full) || !File.Exists(full))
            {
                return;
            }

            var text = RainmeterTextFile.ReadAllText(full);
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var fileDirectory = Path.GetDirectoryName(full)!;
            string? currentSection = null;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 ||
                    line.StartsWith(';') ||
                    line.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    currentSection = line[1..^1].Trim();
                    EnsureSection(currentSection);
                    continue;
                }

                if (currentSection == null)
                {
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                var key = line[..equals].Trim();
                var value = line[(equals + 1)..].Trim();

                if (currentSection.Equals("Variables", StringComparison.OrdinalIgnoreCase) &&
                    IncludePattern.IsMatch(key))
                {
                    var include = StripSurroundingQuotes(ResolveInProgress(value));
                    if (include.Length == 0)
                    {
                        continue;
                    }

                    include = include.Replace('/', Path.DirectorySeparatorChar);
                    var includePath = Path.IsPathRooted(include)
                        ? include
                        : Path.Combine(fileDirectory, include);
                    ParseFile(includePath, depth + 1);
                    continue;
                }

                EnsureSection(currentSection)[key] = value;
                if (currentSection.Equals("Variables", StringComparison.OrdinalIgnoreCase))
                {
                    variables[key] = value;
                }
            }
        }

        ParseFile(fullPath, 0);

        var name = Path.GetFileNameWithoutExtension(fullPath);
        var author = string.Empty;
        var information = string.Empty;

        if (sections.TryGetValue("Metadata", out var metadata))
        {
            if (metadata.TryGetValue("Name", out var metadataName) &&
                !string.IsNullOrWhiteSpace(metadataName))
            {
                name = StripSurroundingQuotes(metadataName);
            }

            if (metadata.TryGetValue("Author", out var metadataAuthor))
            {
                author = StripSurroundingQuotes(metadataAuthor);
            }

            if (metadata.TryGetValue("Information", out var metadataInformation))
            {
                information = StripSurroundingQuotes(metadataInformation);
            }
        }

        if (string.IsNullOrWhiteSpace(author) &&
            sections.TryGetValue("Rainmeter", out var rainmeterSection) &&
            rainmeterSection.TryGetValue("Author", out var skinAuthor))
        {
            author = StripSurroundingQuotes(skinAuthor);
        }

        return new RainmeterSkin(
            fullPath,
            string.IsNullOrWhiteSpace(name) ? "Rainmeter skin" : name.Trim(),
            author.Trim(),
            information.Trim(),
            sections,
            sectionOrder,
            variables,
            skinDirectory,
            resourcesDirectory);
    }

    public string ResolveVariables(string input)
    {
        return ResolveVariablesWith(input, _variables, _resourcesDirectory);
    }

    public string ResolveSectionReferences(string input)
    {
        if (string.IsNullOrEmpty(input) || input.IndexOf('[') < 0)
        {
            return input ?? string.Empty;
        }

        return SectionReferencePattern.Replace(input, match =>
        {
            var inner = match.Groups[1].Value.Trim();
            if (inner.Length == 0 || inner.IndexOf(':') >= 0)
            {
                return match.Value;
            }

            return Measures.ContainsKey(inner) ? EvaluateMeasure(inner) : match.Value;
        });
    }

    public string EvaluateMeasure(string sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            return string.Empty;
        }

        return Measures.TryGetValue(sectionName.Trim(), out var measure)
            ? measure.Evaluate()
            : string.Empty;
    }

    public bool MeasureIsDynamic(string sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            return false;
        }

        return Measures.TryGetValue(sectionName.Trim(), out var measure) && measure.IsDynamic;
    }

    internal double? GetMeasureNumeric(string sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName) ||
            !Measures.TryGetValue(sectionName.Trim(), out var measure))
        {
            return null;
        }

        var text = measure.Evaluate().Trim();
        if (text.Length == 0)
        {
            return 0;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
        {
            return value;
        }

        var match = FirstNumberPattern.Match(text);
        return match.Success &&
               double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            ? value
            : 0;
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

        var match = FirstNumberPattern.Match(cleaned);
        return match.Success &&
               double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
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

    private Dictionary<string, RainmeterMeasure> BuildMeasures()
    {
        var result = new Dictionary<string, RainmeterMeasure>(StringComparer.OrdinalIgnoreCase);
        foreach (var sectionName in _sectionOrder)
        {
            var values = _sections[sectionName];
            if (!values.TryGetValue("Measure", out var type) || string.IsNullOrWhiteSpace(type))
            {
                continue;
            }

            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in values)
            {
                options[key] = ResolveVariables(value);
            }

            result[sectionName] = new RainmeterMeasure(sectionName, type.Trim(), options, this);
        }

        return result;
    }

    private string ResolveOption(string? raw)
    {
        var value = ResolveVariables(raw ?? string.Empty);
        return ResolveSectionReferences(value).Trim();
    }

    private string ResolveStringOption(string? raw)
    {
        return StripSurroundingQuotes(ResolveOption(raw));
    }

    internal static string StripSurroundingQuotes(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            return value[1..^1].Replace("\"\"", "\"");
        }

        return value;
    }

    private static string FindResourcesDirectory(string skinDirectory)
    {
        var directory = new DirectoryInfo(skinDirectory);
        for (var i = 0; i < 4 && directory != null; i++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "@Resources");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(skinDirectory, "@Resources");
    }

    private static string ResolveVariablesWith(
        string input,
        IReadOnlyDictionary<string, string> variables,
        string resourcesDirectory)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input ?? string.Empty;
        }

        for (var i = 0; i < 8; i++)
        {
            var replaced = VariablePattern.Replace(input, match =>
            {
                var key = match.Groups[1].Value;
                switch (key.ToUpperInvariant())
                {
                    case "@":
                        return resourcesDirectory.TrimEnd(
                                   Path.DirectorySeparatorChar,
                                   Path.AltDirectorySeparatorChar)
                               + Path.DirectorySeparatorChar;
                    case "CRLF":
                        return "\n";
                    case "CR":
                        return "\r";
                    case "LF":
                        return "\n";
                    case "TAB":
                        return "\t";
                }

                return variables.TryGetValue(key, out var value) ? value : match.Value;
            });

            if (string.Equals(replaced, input, StringComparison.Ordinal))
            {
                break;
            }

            input = replaced;
        }

        return input;
    }
}
