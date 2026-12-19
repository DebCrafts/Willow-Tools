using System;
using System.Collections.Generic;
using System.Globalization;
using WillowTools.Common.Services;

namespace WillowTools.UI.WinUI;

/// <summary>
/// Slider values for the wallpaper adjustment panel. Kept separate from the
/// gRPC model so a card can carry a lightweight, mutable copy.
/// </summary>
public sealed class WallpaperAdjustmentState
{
    public int Brightness { get; set; }

    public int Contrast { get; set; }

    public int Saturation { get; set; }

    public int Hue { get; set; }

    public int Zoom { get; set; } = 100;

    public int Speed { get; set; } = 100;

    public int Volume { get; set; } = 0;

    public bool IsDefault =>
        Brightness == 0 &&
        Contrast == 0 &&
        Saturation == 0 &&
        Hue == 0 &&
        Zoom == 100 &&
        Speed == 100 &&
        Volume == 0;

    public static WallpaperAdjustmentState From(IReadOnlyDictionary<string, string> properties)
    {
        return new WallpaperAdjustmentState
        {
            Brightness = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.BrightnessKey, 0),
            Contrast = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.ContrastKey, 0),
            Saturation = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.SaturationKey, 0),
            Hue = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.HueKey, 0),
            Zoom = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.ZoomKey, 100),
            Speed = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.SpeedKey, 100),
            Volume = WallpaperAdjustments.GetInt(properties, WallpaperAdjustments.VolumeKey, 0)
        };
    }

    public Dictionary<string, string> ToProperties()
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [WallpaperAdjustments.BrightnessKey] = Brightness.ToString(CultureInfo.InvariantCulture),
            [WallpaperAdjustments.ContrastKey] = Contrast.ToString(CultureInfo.InvariantCulture),
            [WallpaperAdjustments.SaturationKey] = Saturation.ToString(CultureInfo.InvariantCulture),
            [WallpaperAdjustments.HueKey] = Hue.ToString(CultureInfo.InvariantCulture),
            [WallpaperAdjustments.ZoomKey] = Zoom.ToString(CultureInfo.InvariantCulture),
            [WallpaperAdjustments.SpeedKey] = Speed.ToString(CultureInfo.InvariantCulture),
            [WallpaperAdjustments.VolumeKey] = Volume.ToString(CultureInfo.InvariantCulture)
        };
    }

    public void Reset()
    {
        Brightness = 0;
        Contrast = 0;
        Saturation = 0;
        Hue = 0;
        Zoom = 100;
        Speed = 100;
        Volume = 0;
    }

    public void ApplyPreset(string preset)
    {
        switch (preset)
        {
            case "vivid":
                Brightness = 6;
                Contrast = 16;
                Saturation = 34;
                Hue = 0;
                Zoom = 105;
                break;
            case "soft":
                Brightness = 5;
                Contrast = -10;
                Saturation = -20;
                Hue = 0;
                Zoom = 100;
                break;
            case "noir":
                Brightness = -4;
                Contrast = 14;
                Saturation = -100;
                Hue = 0;
                Zoom = 100;
                break;
            default:
                Reset();
                break;
        }
    }
}
