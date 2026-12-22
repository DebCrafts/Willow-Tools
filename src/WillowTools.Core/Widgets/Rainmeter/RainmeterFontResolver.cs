using System.IO;
using System.Windows.Media;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace WillowTools.Core.Widgets.Rainmeter;

/// <summary>
/// Loads custom fonts shipped in a skin's @Resources/Fonts folder before
/// falling back to installed Windows fonts.
/// </summary>
internal static class RainmeterFontResolver
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> ScannedFolders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, MediaFontFamily> Families = new(StringComparer.OrdinalIgnoreCase);

    public static MediaFontFamily Resolve(string? face, string? fontsFolder)
    {
        var requested = string.IsNullOrWhiteSpace(face) ? "Segoe UI" : face.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(fontsFolder) && Directory.Exists(fontsFolder))
        {
            lock (Gate)
            {
                EnsureFolderScanned(fontsFolder);
                if (Families.TryGetValue($"{fontsFolder}|{requested}", out var family))
                {
                    return family;
                }
            }
        }

        return new MediaFontFamily(requested);
    }

    private static void EnsureFolderScanned(string fontsFolder)
    {
        if (!ScannedFolders.Add(fontsFolder))
        {
            return;
        }

        try
        {
            var uri = new Uri(Path.GetFullPath(fontsFolder) + Path.DirectorySeparatorChar);
            foreach (var family in Fonts.GetFontFamilies(uri))
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in family.FamilyNames.Values)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name.Trim());
                    }
                }

                if (!string.IsNullOrWhiteSpace(family.Source))
                {
                    var hash = family.Source.LastIndexOf('#');
                    var sourceName = (hash >= 0 ? family.Source[(hash + 1)..] : family.Source).Trim();
                    if (sourceName.Length > 0)
                    {
                        names.Add(sourceName);
                    }
                }

                foreach (var name in names)
                {
                    Families[$"{fontsFolder}|{name}"] = family;
                }
            }
        }
        catch
        {
            // Unreadable font files simply fall back to system fonts.
        }
    }
}
