using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace WillowTools.Core.Widgets.Rainmeter;

public sealed class RainmeterPackageInfo
{
    public string Name { get; init; } = "Rainmeter package";

    public string Author { get; init; } = string.Empty;

    public string LoadType { get; init; } = string.Empty;

    public string Load { get; init; } = string.Empty;

    public IReadOnlyList<string> SkinFiles { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Reads and safely extracts Rainmeter .rmskin packages, which are ZIP
/// archives containing an RMSKIN.ini manifest and a Skins/ tree.
/// </summary>
public static class RainmeterPackage
{
    private static readonly Regex IncludePattern = new(@"^@include\d*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsPackage(string path) =>
        path.EndsWith(".rmskin", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extracts every file in the archive below <paramref name="destinationFolder"/>.
    /// Entries that would escape the destination folder (Zip Slip) are rejected.
    /// </summary>
    public static void Extract(string archivePath, string destinationFolder)
    {
        Directory.CreateDirectory(destinationFolder);
        var root = Path.GetFullPath(destinationFolder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var relative = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(relative) || relative.EndsWith('/'))
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The package contains an unsafe file path.");
            }

            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            entry.ExtractToFile(target, overwrite: true);
        }
    }

    public static RainmeterPackageInfo ReadInfo(string packageFolder, string fallbackName)
    {
        var manifestValues = ReadIniSection(Path.Combine(packageFolder, "RMSKIN.ini"), "rmskin");
        var name = GetValue(manifestValues, "Name");
        if (string.IsNullOrWhiteSpace(name))
        {
            name = fallbackName;
        }

        var author = GetValue(manifestValues, "Author");
        var loadType = GetValue(manifestValues, "LoadType");
        var load = GetValue(manifestValues, "Load");

        var skins = new List<string>();
        var skinsRoot = Path.Combine(packageFolder, "Skins");
        if (Directory.Exists(skinsRoot))
        {
            foreach (var file in Directory.EnumerateFiles(skinsRoot, "*.ini", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(skinsRoot, file);
                var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(part => part.Equals("@Resources", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                skins.Add(file);
            }
        }

        skins.Sort(StringComparer.OrdinalIgnoreCase);
        return new RainmeterPackageInfo
        {
            Name = name.Trim(),
            Author = author.Trim(),
            LoadType = loadType.Trim(),
            Load = load.Trim(),
            SkinFiles = skins
        };
    }

    private static Dictionary<string, string> ReadIniSection(string path, string sectionName)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            var lines = RainmeterTextFile.ReadAllText(path)
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Split('\n');
            var inSection = false;
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(';'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inSection = line[1..^1].Trim().Equals(sectionName, StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inSection)
                {
                    continue;
                }

                if (IncludePattern.IsMatch(line))
                {
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                result[line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
        }
        catch
        {
            // A malformed manifest should not block importing the skin files.
        }

        return result;
    }

    private static string GetValue(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;
}
