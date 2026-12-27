using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WillowTools.Core.Widgets.Engine;

/// <summary>
/// Rainmeter skin INI reader with sequential @include support, recursive
/// variables, built-in variables and metadata. Mirrors how Rainmeter reads a
/// skin file into sections before measures and meters are created.
/// </summary>
public sealed class SkinDocument
{
    private static readonly Regex IncludePattern = new(@"^@include\d*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex VariablePattern = new(@"#([^#]+)#", RegexOptions.Compiled);
    private static readonly Regex NestedVariablePattern = new(@"\[#([^\[\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex EnvironmentBracketPattern = new(@"\[%([A-Za-z_][A-Za-z0-9_()]*)\]", RegexOptions.Compiled);
    private static readonly Regex EnvironmentLegacyPattern = new(@"%([A-Za-z_][A-Za-z0-9_]*)%", RegexOptions.Compiled);

    private readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _sectionOrder = new();
    private readonly Dictionary<string, string> _rawVariables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _variables = new(StringComparer.OrdinalIgnoreCase);

    private SkinDocument(string fullPath, string resourcesDirectory)
    {
        SkinPath = fullPath;
        SkinDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        FileName = Path.GetFileName(fullPath);
        ConfigName = new DirectoryInfo(SkinDirectory).Name;
        ResourcesDirectory = resourcesDirectory;

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools");
        SettingsDirectory = appData;
        SkinRootDirectory = Path.Combine(appData, "Rainmeter");
        RootConfigDirectory = FindRootConfigDirectory(SkinDirectory, resourcesDirectory);
    }

    public string SkinPath { get; }

    public string SkinDirectory { get; }

    public string FileName { get; }

    public string ConfigName { get; }

    public string ResourcesDirectory { get; }

    public string RootConfigDirectory { get; }

    public string SkinRootDirectory { get; }

    public string SettingsDirectory { get; }

    public string Name { get; private set; } = "Rainmeter skin";

    public string Author { get; private set; } = string.Empty;

    public string Information { get; private set; } = string.Empty;

    public string Version { get; private set; } = string.Empty;

    public int SyntaxVersion { get; private set; } = 1;

    public IReadOnlyList<string> SectionOrder => _sectionOrder;

    public IReadOnlyDictionary<string, string> Variables => _variables;

    public static SkinDocument Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("Rainmeter skin file was not found.", path);
        }

        var fullPath = Path.GetFullPath(path);
        var skinDirectory = Path.GetDirectoryName(fullPath)!;
        var resources = FindResourcesDirectory(skinDirectory);
        var document = new SkinDocument(fullPath, resources);
        document.Parse();

        var fallbackName = Path.GetFileNameWithoutExtension(fullPath);
        var name = fallbackName;
        var author = string.Empty;
        var information = string.Empty;
        var version = string.Empty;

        if (document._sections.TryGetValue("Metadata", out var metadata))
        {
            if (metadata.TryGetValue("Name", out var metadataName) && !string.IsNullOrWhiteSpace(metadataName))
            {
                name = StripQuotes(document.ExpandVariables(metadataName, null));
            }

            if (metadata.TryGetValue("Author", out var metadataAuthor))
            {
                author = StripQuotes(document.ExpandVariables(metadataAuthor, null));
            }

            if (metadata.TryGetValue("Information", out var metadataInformation))
            {
                information = StripQuotes(document.ExpandVariables(metadataInformation, null));
            }

            if (metadata.TryGetValue("Version", out var metadataVersion))
            {
                version = StripQuotes(document.ExpandVariables(metadataVersion, null));
            }
        }

        if (string.IsNullOrWhiteSpace(author) &&
            document._sections.TryGetValue("Rainmeter", out var rainmeter) &&
            rainmeter.TryGetValue("Author", out var authorOption))
        {
            author = StripQuotes(document.ExpandVariables(authorOption, null));
        }

        document.Name = string.IsNullOrWhiteSpace(name) ? fallbackName : name.Trim();
        document.Author = author.Trim();
        document.Information = information.Trim();
        document.Version = version.Trim();

        if (document._sections.TryGetValue("Rainmeter", out var rainmeterSection) &&
            rainmeterSection.TryGetValue("SyntaxVersion", out var syntaxRaw) &&
            int.TryParse(document.ExpandVariables(syntaxRaw, null).Trim(), out var syntaxVersion))
        {
            document.SyntaxVersion = Math.Clamp(syntaxVersion, 1, 2);
        }

        document.BuildVariables();
        return document;
    }

    /// <summary>
    /// Reads the display metadata of a skin without building the engine.
    /// </summary>
    public static SkinDocument LoadMetadata(string path) => Load(path);

    public bool HasSection(string name) => _sections.ContainsKey(name);

    public IReadOnlyDictionary<string, string>? GetSection(string name)
    {
        return _sections.TryGetValue(name, out var values) ? values : null;
    }

    public string? GetRaw(string section, string key)
    {
        return _sections.TryGetValue(section, out var values) && values.TryGetValue(key, out var value)
            ? value
            : null;
    }

    public bool TryGetVariable(string name, out string value) => _variables.TryGetValue(name, out value!);

    public bool TryGetBuiltInVariable(string name, out string value)
    {
        switch (name.ToUpperInvariant())
        {
            case "@":
                value = WithTrailingSeparator(ResourcesDirectory);
                return true;
            case "CRLF":
            case "LF":
                value = "\n";
                return true;
            case "CR":
                value = "\r";
                return true;
            case "TAB":
                value = "\t";
                return true;
            case "CURRENTPATH":
                value = WithTrailingSeparator(SkinDirectory);
                return true;
            case "CURRENTFILE":
                value = FileName;
                return true;
            case "CURRENTCONFIG":
                value = ConfigName;
                return true;
            case "ROOTCONFIGPATH":
                value = WithTrailingSeparator(RootConfigDirectory);
                return true;
            case "SKINSPATH":
                value = WithTrailingSeparator(SkinRootDirectory);
                return true;
            case "SETTINGSPATH":
                value = WithTrailingSeparator(SettingsDirectory);
                return true;
            case "PROGRAMDRIVE":
                value = Path.GetPathRoot(AppContext.BaseDirectory) ?? "C:\\";
                return true;
            case "PROGRAMPATH":
                value = WithTrailingSeparator(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return true;
            default:
                value = string.Empty;
                return false;
        }
    }

    /// <summary>
    /// Expands #Var#, [#Var], built-in variables and environment variables.
    /// Escaped references such as #*Var*# are restored literally.
    /// </summary>
    public string ExpandVariables(string? input, Func<string, string?>? overrideLookup)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var value = input;
        var protectedLiterals = new List<string>();

        string Protect(string literal)
        {
            protectedLiterals.Add(literal);
            return $"\u0001{protectedLiterals.Count - 1}\u0002";
        }

        bool TryLookup(string key, out string resolved)
        {
            if (overrideLookup != null)
            {
                var fromOverride = overrideLookup(key);
                if (fromOverride != null)
                {
                    resolved = fromOverride;
                    return true;
                }
            }

            if (_variables.TryGetValue(key, out var documentValue))
            {
                resolved = documentValue;
                return true;
            }

            return TryGetBuiltInVariable(key, out resolved!);
        }

        for (var pass = 0; pass < 10; pass++)
        {
            var changed = false;

            value = VariablePattern.Replace(value, match =>
            {
                var key = match.Groups[1].Value;
                if (key.Length >= 2 && key[0] == '*' && key[^1] == '*')
                {
                    changed = true;
                    return Protect("#" + key[1..^1] + "#");
                }

                if (TryLookup(key, out var resolved))
                {
                    changed = true;
                    return resolved;
                }

                return match.Value;
            });

            value = NestedVariablePattern.Replace(value, match =>
            {
                var key = match.Groups[1].Value.Trim();
                if (key.Length >= 2 && key[0] == '*' && key[^1] == '*')
                {
                    changed = true;
                    return Protect("[" + key[1..^1] + "]");
                }

                if (TryLookup(key, out var resolved))
                {
                    changed = true;
                    return resolved;
                }

                return match.Value;
            });

            value = EnvironmentBracketPattern.Replace(value, match =>
            {
                var environment = Environment.GetEnvironmentVariable(match.Groups[1].Value);
                if (environment == null)
                {
                    return match.Value;
                }

                changed = true;
                return environment;
            });

            if (SyntaxVersion <= 1)
            {
                value = EnvironmentLegacyPattern.Replace(value, match =>
                {
                    var environment = Environment.GetEnvironmentVariable(match.Groups[1].Value);
                    if (environment == null)
                    {
                        return match.Value;
                    }

                    changed = true;
                    return environment;
                });
            }

            if (!changed)
            {
                break;
            }
        }

        for (var i = protectedLiterals.Count - 1; i >= 0; i--)
        {
            value = value.Replace($"\u0001{i}\u0002", protectedLiterals[i], StringComparison.Ordinal);
        }

        return value;
    }

    public string ResolveSkinPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        try
        {
            return Path.GetFullPath(Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(SkinDirectory, trimmed));
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string StripQuotes(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            return value[1..^1].Replace("\"\"", "\"");
        }

        return value;
    }

    public static string WithTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    private void Parse()
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawVariables = _rawVariables;

        string? ResolveCurrentVariable(string name, HashSet<string> stack)
        {
            if (!rawVariables.TryGetValue(name, out var raw))
            {
                return null;
            }

            if (!stack.Add(name))
            {
                return raw;
            }

            try
            {
                return ExpandVariables(raw, key => key.Equals(name, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : ResolveCurrentVariable(key, stack));
            }
            finally
            {
                stack.Remove(name);
            }
        }

        void ParseFile(string filePath, int depth)
        {
            if (depth > 12)
            {
                return;
            }

            string full;
            try
            {
                full = Path.GetFullPath(filePath);
            }
            catch
            {
                return;
            }

            if (!visited.Add(full) || !File.Exists(full))
            {
                return;
            }

            string text;
            try
            {
                text = SkinTextReader.ReadAllText(full);
            }
            catch
            {
                return;
            }

            var lines = SplitLines(text);
            var fileDirectory = Path.GetDirectoryName(full) ?? SkinDirectory;
            string? currentSection = null;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                if (line[0] == '\uFEFF')
                {
                    line = line.TrimStart('\uFEFF').Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }
                }

                if (line[0] == '[' && line[^1] == ']' && line.Length > 2)
                {
                    currentSection = line[1..^1].Trim();
                    EnsureSection(currentSection);
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals <= 0 || currentSection == null)
                {
                    continue;
                }

                var key = line[..equals].Trim();
                var value = line[(equals + 1)..].Trim();
                if (key.Length == 0)
                {
                    continue;
                }

                if (IncludePattern.IsMatch(key))
                {
                    var includeText = ExpandVariables(value, name => ResolveCurrentVariable(name, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
                    includeText = StripQuotes(includeText);
                    if (includeText.Length == 0)
                    {
                        continue;
                    }

                    includeText = includeText.Replace('/', Path.DirectorySeparatorChar);
                    var includePath = Path.IsPathRooted(includeText)
                        ? includeText
                        : Path.Combine(fileDirectory, includeText);
                    ParseFile(includePath, depth + 1);
                    continue;
                }

                EnsureSection(currentSection)[key] = value;
                if (currentSection.Equals("Variables", StringComparison.OrdinalIgnoreCase))
                {
                    rawVariables[key] = value;
                }
            }
        }

        ParseFile(SkinPath, 0);
    }

    private void BuildVariables()
    {
        var memo = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string Resolve(string name)
        {
            if (memo.TryGetValue(name, out var cached))
            {
                return cached;
            }

            if (!_rawVariables.TryGetValue(name, out var raw))
            {
                return string.Empty;
            }

            if (!stack.Add(name))
            {
                return raw;
            }

            try
            {
                var value = ExpandVariables(raw, key =>
                {
                    if (key.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    if (_rawVariables.ContainsKey(key))
                    {
                        return Resolve(key);
                    }

                    return null;
                });
                memo[name] = value;
                return value;
            }
            finally
            {
                stack.Remove(name);
            }
        }

        foreach (var name in _rawVariables.Keys)
        {
            _variables[name] = Resolve(name);
        }
    }

    private Dictionary<string, string> EnsureSection(string name)
    {
        if (!_sections.TryGetValue(name, out var section))
        {
            section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _sections[name] = section;
            _sectionOrder.Add(name);
        }

        return section;
    }

    private static string[] SplitLines(string text)
    {
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    private static string FindResourcesDirectory(string skinDirectory)
    {
        var directory = new DirectoryInfo(skinDirectory);
        for (var i = 0; i < 6 && directory != null; i++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "@Resources");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(skinDirectory, "@Resources");
    }

    private static string FindRootConfigDirectory(string skinDirectory, string resourcesDirectory)
    {
        try
        {
            if (Directory.Exists(resourcesDirectory))
            {
                var parent = Path.GetDirectoryName(resourcesDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrEmpty(parent))
                {
                    return parent;
                }
            }
        }
        catch
        {
            // Fall through to the skin folder.
        }

        return skinDirectory;
    }
}

/// <summary>
/// Reads Rainmeter text files, handling UTF-8, UTF-16 (with or without BOM)
/// and legacy single-byte files.
/// </summary>
internal static class SkinTextReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string ReadAllText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Decode(bytes);
    }

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        // Heuristic for BOM-less UTF-16 text (common with older skin files).
        if (bytes.Length >= 4 && bytes.Length % 2 == 0)
        {
            var zeroEven = 0;
            var zeroOdd = 0;
            var sample = Math.Min(bytes.Length, 512);
            for (var i = 0; i < sample; i += 2)
            {
                if (bytes[i] == 0)
                {
                    zeroEven++;
                }

                if (bytes[i + 1] == 0)
                {
                    zeroOdd++;
                }
            }

            if (zeroOdd > sample / 8 && zeroEven == 0)
            {
                return Encoding.Unicode.GetString(bytes);
            }

            if (zeroEven > sample / 8 && zeroOdd == 0)
            {
                return Encoding.BigEndianUnicode.GetString(bytes);
            }
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
