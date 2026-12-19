using System.Collections.Concurrent;
using System.Diagnostics;

namespace WillowTools.Common;

/// <summary>
/// Shared file-system locations and developer-mode executable discovery.
/// </summary>
public static class AppPaths
{
    public static string AppData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WillowTools");

    public static string WallpaperLibrary { get; } = Path.Combine(AppData, "Wallpapers");

    public static string Logs { get; } = Path.Combine(AppData, "Logs");

    // Memoization cache for executable discovery
    private static readonly ConcurrentDictionary<(string, string?), string?> s_executableCache = new();

    /// <summary>
    /// Finds an executable produced by one of the sister projects. When the app
    /// is installed both exes sit next to each other; during development we walk
    /// up to the repository root and look inside the project's bin folder.
    /// </summary>
    public static string? FindProjectExecutable(string assemblyName, string? explicitPathEnvironmentVariable = null)
    {
        var cacheKey = (assemblyName, explicitPathEnvironmentVariable);
        if (s_executableCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var environmentPath = explicitPathEnvironmentVariable == null
            ? null
            : Environment.GetEnvironmentVariable(explicitPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentPath) && File.Exists(environmentPath))
        {
            s_executableCache[cacheKey] = environmentPath;
            return environmentPath;
        }

        var fileName = assemblyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? assemblyName
            : assemblyName + ".exe";

        var local = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(local))
        {
            s_executableCache[cacheKey] = local;
            return local;
        }

        try
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            for (var depth = 0; depth < 8 && directory != null; depth++, directory = directory.Parent)
            {
                var projectBin = Path.Combine(directory.FullName, "src", assemblyName, "bin");
                if (Directory.Exists(projectBin))
                {
                    // Stream enumeration tracking max LastWriteTimeUtc without full sort
                    string? match = null;
                    DateTime latestWrite = DateTime.MinValue;
                    foreach (var file in Directory.EnumerateFiles(projectBin, fileName, SearchOption.AllDirectories))
                    {
                        var writeTime = File.GetLastWriteTimeUtc(file);
                        if (writeTime > latestWrite)
                        {
                            latestWrite = writeTime;
                            match = file;
                        }
                    }
                    if (match != null)
                    {
                        s_executableCache[cacheKey] = match;
                        return match;
                    }
                }

                var direct = Path.Combine(directory.FullName, fileName);
                if (File.Exists(direct))
                {
                    s_executableCache[cacheKey] = direct;
                    return direct;
                }
            }
        }
        catch
        {
            // Executable discovery is best-effort.
        }

        s_executableCache[cacheKey] = null;
        return null;
    }

    public static bool TryStartExecutable(string? path, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory
            };

            if (!string.IsNullOrWhiteSpace(arguments))
            {
                info.Arguments = arguments;
            }

            Process.Start(info);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
