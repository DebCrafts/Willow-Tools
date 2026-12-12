using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WillowTools.Common;
using WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;
using CommonTaskbarMode = WillowTools.Common.Services.TaskbarMode;

namespace WillowTools.UI.WinUI;

/// <summary>
/// Small presentation helpers shared by the dashboard pages.
/// </summary>
internal static class Ui
{
    public static async Task ShowMessageAsync(FrameworkElement owner, string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = owner.XamlRoot,
                Title = title,
                Content = message,
                PrimaryButtonText = "Got it",
                DefaultButton = ContentDialogButton.Primary
            };

            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    public static ImageSource? LoadThumbnail(string? path, int decodeWidth = 480)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage
            {
                DecodePixelWidth = decodeWidth,
                UriSource = new Uri(path, UriKind.Absolute)
            };
            return image;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Thumbnail load failed for {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Reads the URL or local page path from a .webs metadata file.
    /// </summary>
    public static string? ReadWebUrl(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path).Trim();
            if (text.StartsWith('{'))
            {
                using var document = JsonDocument.Parse(text);
                foreach (var name in new[] { "url", "Url", "URL" })
                {
                    if (document.RootElement.TryGetProperty(name, out var url))
                    {
                        return url.GetString();
                    }
                }
            }

            return text.Length > 0 ? text : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not read web wallpaper metadata {path}: {ex.Message}");
            return null;
        }
    }

    public static string WallpaperTypeLabel(GrpcCommon.WallpaperType type)
    {
        return type switch
        {
            GrpcCommon.WallpaperType.Image => "Image",
            GrpcCommon.WallpaperType.Video => "Video",
            GrpcCommon.WallpaperType.Web => "Web",
            GrpcCommon.WallpaperType.Gif => "GIF",
            GrpcCommon.WallpaperType.Slideshow => "Slideshow",
            GrpcCommon.WallpaperType.Application => "Application",
            _ => "Wallpaper"
        };
    }

    public static string WallpaperGlyph(GrpcCommon.WallpaperType type)
    {
        return type switch
        {
            GrpcCommon.WallpaperType.Video => "\uE714",
            GrpcCommon.WallpaperType.Web => "\uE774",
            GrpcCommon.WallpaperType.Gif => "\uE91B",
            _ => "\uE91B"
        };
    }

    public static Brush CreateTileBrush(GrpcCommon.WallpaperInfo wallpaper)
    {
        var baseColor = ParseColor(
            wallpaper.Properties.TryGetValue("color", out var color) ? color : "#1B3527",
            ParseColor("#1B3527", Windows.UI.Color.FromArgb(255, 27, 53, 39)));

        if (wallpaper.Properties.TryGetValue("solid", out var solid) &&
            solid.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            var lighter = Windows.UI.Color.FromArgb(
                255,
                (byte)Math.Min(255, baseColor.R + 46),
                (byte)Math.Min(255, baseColor.G + 52),
                (byte)Math.Min(255, baseColor.B + 46));

            return new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = lighter, Offset = 0 },
                    new GradientStop { Color = baseColor, Offset = 1 }
                }
            };
        }

        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 22, 43, 31), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 12, 23, 16), Offset = 1 }
            }
        };
    }

    public static bool TryParseColor(string? text, out Windows.UI.Color color)
    {
        color = Windows.UI.Color.FromArgb(255, 11, 15, 12);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (!value.StartsWith('#'))
        {
            value = "#" + value;
        }

        if (value.Length != 7)
        {
            return false;
        }

        try
        {
            var r = byte.Parse(value.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var g = byte.Parse(value.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var b = byte.Parse(value.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            color = Windows.UI.Color.FromArgb(255, r, g, b);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Windows.UI.Color ParseColor(string? text, Windows.UI.Color fallback)
    {
        return TryParseColor(text, out var color) ? color : fallback;
    }

    public static string FriendlyMode(CommonTaskbarMode mode)
    {
        return mode switch
        {
            CommonTaskbarMode.Clear => "Clear",
            CommonTaskbarMode.Blur => "Blur",
            CommonTaskbarMode.Acrylic => "Acrylic",
            CommonTaskbarMode.Fluent => "Fluent",
            CommonTaskbarMode.Color => "Solid tint",
            CommonTaskbarMode.Wallpaper => "Wallpaper tint",
            _ => "Windows default"
        };
    }

    public static IReadOnlyList<ModeOption> ModeOptions { get; } = new List<ModeOption>
    {
        new(CommonTaskbarMode.None, "Windows default", "The native taskbar, untouched."),
        new(CommonTaskbarMode.Clear, "Clear", "A clean, mostly transparent bar."),
        new(CommonTaskbarMode.Blur, "Blur", "Soft blur behind the taskbar."),
        new(CommonTaskbarMode.Acrylic, "Acrylic", "Translucent acrylic with a tint."),
        new(CommonTaskbarMode.Fluent, "Fluent", "Fluent acrylic, close to Windows 11."),
        new(CommonTaskbarMode.Color, "Solid tint", "A solid colour with your opacity."),
        new(CommonTaskbarMode.Wallpaper, "Wallpaper tint", "Blend the taskbar into the wallpaper.")
    };

    public static void OpenPath(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    public static string MonitorLabel(GrpcCommon.DisplayMonitor monitor)
    {
        var primary = monitor.IsPrimary ? " · primary" : string.Empty;
        return $"Display {monitor.Index + 1} — {monitor.Width} × {monitor.Height}{primary}";
    }

    public static string AppDataPath => AppPaths.AppData;

    public static string WallpaperPath => AppPaths.WallpaperLibrary;
}

public sealed class ModeOption
{
    public ModeOption(CommonTaskbarMode value, string label, string description)
    {
        Value = value;
        Label = label;
        Description = description;
    }

    public CommonTaskbarMode Value { get; }

    public string Label { get; }

    public string Description { get; }
}

public sealed class MonitorOption
{
    public MonitorOption(int index, string label)
    {
        Index = index;
        Label = label;
    }

    public int Index { get; }

    public string Label { get; }
}

public sealed class WallpaperCardItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string TypeLabel { get; init; }
    public required string Glyph { get; init; }
    public required GrpcCommon.WallpaperType WallpaperType { get; init; }
    public required string SourcePath { get; init; }
    public string? ThumbnailPath { get; init; }
    public string? WebUrl { get; init; }
    public bool IsSolid { get; init; }
    public ImageSource? Thumbnail { get; init; }
    public Visibility ThumbnailVisibility => Thumbnail == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GlyphVisibility => Thumbnail == null ? Visibility.Visible : Visibility.Collapsed;
    public Brush TileBrush { get; init; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 43, 31));
    public bool IsActive { get; init; }
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Brush CardBorderBrush => IsActive
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(150, 143, 203, 161))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(34, 255, 255, 255));
    public string StatusLabel => IsActive ? "On your desktop" : string.Empty;
    public string TypeBadge => IsSolid
        ? "COLOUR"
        : WallpaperType switch
        {
            GrpcCommon.WallpaperType.Video => "VIDEO",
            GrpcCommon.WallpaperType.Web => "WEB",
            GrpcCommon.WallpaperType.Gif => "GIF",
            GrpcCommon.WallpaperType.Slideshow => "SLIDESHOW",
            GrpcCommon.WallpaperType.Application => "APP",
            _ => "IMAGE"
        };
    public string TypeGlyph => Glyph;
    public string PreviewHint => IsSolid
        ? "Click to inspect this solid colour"
        : WallpaperType switch
        {
            GrpcCommon.WallpaperType.Video => "Click to play a muted, looping preview",
            GrpcCommon.WallpaperType.Web => "Click to see the rendered web wallpaper",
            GrpcCommon.WallpaperType.Gif => "Click to play the full animation",
            GrpcCommon.WallpaperType.Slideshow => "Click to preview the slideshow",
            GrpcCommon.WallpaperType.Application => "Click to inspect this application wallpaper",
            _ => "Click to inspect the full image"
        };
}

public sealed class WidgetCardItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string TypeLabel { get; init; }
    public required string Glyph { get; init; }
    public bool IsActive { get; init; }
    public string ButtonText => IsActive ? "Remove" : "Add to desktop";
    public string StatusLabel => IsActive ? "Live on the desktop" : "Ready to add";
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Brush CardBorderBrush => IsActive
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(150, 143, 203, 161))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(34, 255, 255, 255));
    public Brush StatusBrush => IsActive
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 143, 203, 161))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 147, 169, 154));
}
