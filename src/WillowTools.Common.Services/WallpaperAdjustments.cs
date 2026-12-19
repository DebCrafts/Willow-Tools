using System.Globalization;

namespace WillowTools.Common.Services;

/// <summary>
/// Shared keys and helpers for the per-wallpaper appearance adjustments shown
/// on the wallpapers page and applied by the live wallpaper renderer.
/// </summary>
public static class WallpaperAdjustments
{
    public const string BrightnessKey = "adjust.brightness";
    public const string ContrastKey = "adjust.contrast";
    public const string SaturationKey = "adjust.saturation";
    public const string HueKey = "adjust.hue";
    public const string ZoomKey = "adjust.zoom";
    public const string SpeedKey = "adjust.speed";
    public const string VolumeKey = "adjust.volume";

    public static readonly string[] Keys =
    {
        BrightnessKey,
        ContrastKey,
        SaturationKey,
        HueKey,
        ZoomKey,
        SpeedKey,
        VolumeKey
    };

    public static bool IsAdjustmentKey(string key)
    {
        return key.StartsWith("adjust.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Copies only the adjustment entries from a property bag.
    /// </summary>
    public static Dictionary<string, string> Extract(IReadOnlyDictionary<string, string> properties)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Keys)
        {
            if (properties.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// Overlays adjustment values on top of a wallpaper's intrinsic properties
    /// so stored colour metadata such as <c>solid</c> is never lost.
    /// </summary>
    public static Dictionary<string, string> Merge(
        IReadOnlyDictionary<string, string> properties,
        IReadOnlyDictionary<string, string> adjustments)
    {
        var merged = new Dictionary<string, string>(properties, StringComparer.OrdinalIgnoreCase);
        foreach (var key in Keys)
        {
            if (adjustments.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    public static int GetInt(IReadOnlyDictionary<string, string> properties, string key, int fallback)
    {
        return properties.TryGetValue(key, out var text) &&
               int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public static double GetDouble(IReadOnlyDictionary<string, string> properties, string key, double fallback)
    {
        return properties.TryGetValue(key, out var text) &&
               double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    /// <summary>
    /// Builds the CSS filter used by the live wallpaper player. Brightness,
    /// contrast and saturation are stored as -100..100 percentages.
    /// </summary>
    public static string BuildCssFilter(IReadOnlyDictionary<string, string> properties)
    {
        var brightness = 1 + GetInt(properties, BrightnessKey, 0) / 100.0;
        var contrast = 1 + GetInt(properties, ContrastKey, 0) / 100.0;
        var saturation = 1 + GetInt(properties, SaturationKey, 0) / 100.0;
        var hue = GetInt(properties, HueKey, 0);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"brightness({Math.Clamp(brightness, 0, 3):0.###}) contrast({Math.Clamp(contrast, 0, 3):0.###}) saturate({Math.Clamp(saturation, 0, 3):0.###}) hue-rotate({hue}deg)");
    }
}
