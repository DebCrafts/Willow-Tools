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

    /// <summary>
    /// Finds an executable produced by one of the sister projects. When the app
    /// is installed both exes sit next to each other; during development we walk
    /// up to the repository root and look inside the project's bin folder.
    /// </summary>
    public static string? FindProjectExecutable(string assemblyName, string? explicitPathEnvironmentVariable = null)
    {
        var environmentPath = explicitPathEnvironmentVariable == null
            ? null
            : Environment.GetEnvironmentVariable(explicitPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentPath) && File.Exists(environmentPath))
        {
            return environmentPath;
        }

        var fileName = assemblyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? assemblyName
            : assemblyName + ".exe";

        var local = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(local))
        {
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
                    var match = Directory.EnumerateFiles(projectBin, fileName, SearchOption.AllDirectories)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (match != null)
                    {
                        return match;
                    }
                }

                var direct = Path.Combine(directory.FullName, fileName);
                if (File.Exists(direct))
                {
                    return direct;
                }
            }
        }
        catch
        {
            // Executable discovery is best-effort.
        }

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
