using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaColor = System.Windows.Media.Color;

namespace WillowTools.Core.Widgets.Engine;

public enum SkinHoverMode
{
    None = 0,
    Hide = 1,
    FadeIn = 2,
    FadeOut = 3
}

public sealed record SkinContextItem(string? Title, string Action, bool IsSeparator);

/// <summary>
/// Parsed [Rainmeter] section of a skin. Options mirror Rainmeter's skin
/// window behavior: update interval, background, z-order, hover, dragging,
/// click-through and skin-level mouse actions.
/// </summary>
public sealed class SkinOptions
{
    public const string DefaultSolidColor = "128,128,128,255";

    public int UpdateMilliseconds { get; init; } = 1000;

    public int DefaultUpdateDivider { get; init; } = 1;

    public bool DynamicWindowSize { get; init; }

    public double? SkinWidth { get; init; }

    public double? SkinHeight { get; init; }

    public int BackgroundMode { get; init; } = 1;

    public string BackgroundImagePath { get; init; } = string.Empty;

    public (int Width, int Height) BackgroundImageSize { get; init; }

    public string BackgroundColor { get; init; } = string.Empty;

    public string BackgroundColor2 { get; init; } = string.Empty;

    public double BackgroundGradientAngle { get; init; }

    public (double Left, double Top, double Right, double Bottom) BackgroundMargins { get; init; }

    public int ZPosition { get; init; }

    public SkinHoverMode OnHover { get; init; }

    public int AlphaValue { get; init; } = 255;

    public int FadeDuration { get; init; } = 250;

    public double Zoom { get; init; } = 1.0;

    public bool Draggable { get; init; } = true;

    public bool SnapEdges { get; init; } = true;

    public bool ClickThrough { get; init; }

    public bool KeepOnScreen { get; init; } = true;

    public bool SavePosition { get; init; } = true;

    public bool StartHidden { get; init; }

    public bool AutoSelectScreen { get; init; }

    public bool ToolTipHidden { get; init; }

    public bool MouseActionCursor { get; init; } = true;

    public string WindowX { get; init; } = string.Empty;

    public string WindowY { get; init; } = string.Empty;

    public double AnchorX { get; init; }

    public double AnchorY { get; init; }

    public (double Left, double Top, double Right, double Bottom) DragMargins { get; init; }

    public string Group { get; init; } = string.Empty;

    public string DragGroup { get; init; } = string.Empty;

    public string SelectedColor { get; init; } = string.Empty;

    public string OnRefreshAction { get; init; } = string.Empty;

    public string OnUpdateAction { get; init; } = string.Empty;

    public string OnCloseAction { get; init; } = string.Empty;

    public string OnFocusAction { get; init; } = string.Empty;

    public string OnUnfocusAction { get; init; } = string.Empty;

    public string OnWakeAction { get; init; } = string.Empty;

    public string OnDisplayMetricsChangeAction { get; init; } = string.Empty;

    public string OnVisibilityChangeAction { get; init; } = string.Empty;

    public IReadOnlyList<SkinContextItem> ContextItems { get; init; } = Array.Empty<SkinContextItem>();

    /// <summary>Skin-level mouse actions keyed by Rainmeter option name.</summary>
    public IReadOnlyDictionary<string, string> Actions { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string GetAction(string key) => Actions.TryGetValue(key, out var value) ? value : string.Empty;

    public static SkinOptions Parse(SkinDocument document)
    {
        var section = document.GetSection("Rainmeter") ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string Expand(string? raw) => raw == null ? string.Empty : document.ExpandVariables(raw, null).Trim();

        string Value(string key) => Expand(Get(section, key));

        string? Raw(string key) => Get(section, key);

        double Eval(string? raw, double fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            return SkinValues.ParseDouble(Expand(raw), null, fallback);
        }

        double? OptionalNumber(string key)
        {
            var text = Value(key);
            if (text.Length == 0)
            {
                return null;
            }

            var number = SkinValues.ParseDouble(text, null, 0);
            return number > 0 ? number : null;
        }

        var margins = ParseFourNumbers(Value("BackgroundMargins"));
        var dragMargins = ParseFourNumbers(Value("DragMargins"));

        var zPosition = ParseZPosition(Raw("ZPosition"), 99);
        if (zPosition == 99)
        {
            zPosition = ParseZPosition(Raw("AlwaysOnTop"), 0);
        }

        if (zPosition < -2 || zPosition > 2)
        {
            zPosition = 0;
        }

        var hover = (int)Math.Round(Eval(Raw("OnHover"), 0));
        if (Raw("OnHover") == null && Raw("HideOnMouseOver") != null)
        {
            hover = (int)Math.Round(Eval(Raw("HideOnMouseOver"), 0));
        }

        var hoverMode = hover is >= 0 and <= 3 ? (SkinHoverMode)hover : SkinHoverMode.None;

        var update = ParseUpdateMilliseconds(Raw("Update"), document);

        var backgroundImage = ResolveBackgroundImage(document, Value("Background"), out var backgroundSize);

        var backgroundMode = (int)Math.Round(Eval(Raw("BackgroundMode"), 0));
        if (backgroundMode is < 0 or > 4)
        {
            backgroundMode = 1;
        }

        if (backgroundMode is 0 or 3 or 4 && backgroundImage.Length == 0)
        {
            // Rainmeter falls back to a transparent background when an image
            // background mode has no usable image.
            backgroundMode = 1;
        }

        var solidColor = Value("SolidColor");
        if (backgroundMode == 2 && solidColor.Length == 0)
        {
            solidColor = DefaultSolidColor;
        }

        var alpha = (int)Math.Round(Eval(Raw("AlphaValue"), 255));
        var fade = (int)Math.Round(Eval(Raw("FadeDuration"), 250));
        var zoom = Eval(Raw("Zoom"), 1.0);
        if (zoom <= 0)
        {
            zoom = 1.0;
        }

        zoom = Math.Clamp(zoom, 0.1, 8.0);

        var contextItems = new List<SkinContextItem>();
        for (var i = 1; i <= 25; i++)
        {
            var suffix = i == 1 ? string.Empty : i.ToString(CultureInfo.InvariantCulture);
            var titleRaw = Raw("ContextTitle" + suffix);
            if (titleRaw == null)
            {
                break;
            }

            var title = Expand(titleRaw);
            if (title.Length == 0)
            {
                break;
            }

            var action = Raw("ContextAction" + suffix) ?? string.Empty;
            if (title.All(ch => ch == '-'))
            {
                contextItems.Add(new SkinContextItem(null, string.Empty, true));
                continue;
            }

            if (string.IsNullOrWhiteSpace(action))
            {
                break;
            }

            if (title.Length > 30)
            {
                title = title[..29] + "…";
            }

            contextItems.Add(new SkinContextItem(title, action, false));
        }

        var actions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in MouseActionNames.All)
        {
            var raw = Raw(key);
            if (raw != null)
            {
                actions[key] = raw;
            }
        }

        return new SkinOptions
        {
            UpdateMilliseconds = update,
            DefaultUpdateDivider = (int)Math.Round(Eval(Raw("DefaultUpdateDivider"), 1)),
            DynamicWindowSize = Eval(Raw("DynamicWindowSize"), 0) != 0,
            SkinWidth = OptionalNumber("SkinWidth"),
            SkinHeight = OptionalNumber("SkinHeight"),
            BackgroundMode = backgroundMode,
            BackgroundImagePath = backgroundImage,
            BackgroundImageSize = backgroundSize,
            BackgroundColor = solidColor,
            BackgroundColor2 = Value("SolidColor2"),
            BackgroundGradientAngle = Eval(Raw("GradientAngle"), 0),
            BackgroundMargins = margins,
            ZPosition = zPosition,
            OnHover = hoverMode,
            AlphaValue = Math.Clamp(alpha, 0, 255),
            FadeDuration = Math.Max(0, fade),
            Zoom = zoom,
            Draggable = Eval(Raw("Draggable"), 1) != 0,
            SnapEdges = Eval(Raw("SnapEdges"), 1) != 0,
            ClickThrough = Eval(Raw("ClickThrough"), 0) != 0,
            KeepOnScreen = Eval(Raw("KeepOnScreen"), 1) != 0,
            SavePosition = Eval(Raw("SavePosition"), 1) != 0,
            StartHidden = Eval(Raw("StartHidden"), 0) != 0,
            AutoSelectScreen = Eval(Raw("AutoSelectScreen"), 0) != 0,
            ToolTipHidden = Eval(Raw("ToolTipHidden"), 0) != 0,
            MouseActionCursor = Eval(Raw("MouseActionCursor"), 1) != 0,
            WindowX = Value("WindowX"),
            WindowY = Value("WindowY"),
            AnchorX = Eval(Raw("AnchorX"), 0),
            AnchorY = Eval(Raw("AnchorY"), 0),
            DragMargins = dragMargins,
            Group = Value("Group"),
            DragGroup = Value("DragGroup"),
            SelectedColor = Value("SelectedColor"),
            OnRefreshAction = Raw("OnRefreshAction") ?? string.Empty,
            OnUpdateAction = Raw("OnUpdateAction") ?? string.Empty,
            OnCloseAction = Raw("OnCloseAction") ?? string.Empty,
            OnFocusAction = Raw("OnFocusAction") ?? string.Empty,
            OnUnfocusAction = Raw("OnUnfocusAction") ?? string.Empty,
            OnWakeAction = Raw("OnWakeAction") ?? string.Empty,
            OnDisplayMetricsChangeAction = Raw("OnDisplayMetricsChangeAction") ?? string.Empty,
            OnVisibilityChangeAction = Raw("OnVisibilityChangeAction") ?? string.Empty,
            ContextItems = contextItems,
            Actions = actions
        };
    }

    private static string? Get(IReadOnlyDictionary<string, string> section, string key)
    {
        return section.TryGetValue(key, out var value) ? value : null;
    }

    private static int ParseZPosition(string? raw, int fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var text = SkinDocument.StripQuotes(raw).Trim();
        return text.ToLowerInvariant() switch
        {
            "ondesktop" => -2,
            "onbottom" => -1,
            "normal" => 0,
            "ontop" => 1,
            "ontopmost" or "topmost" => 2,
            _ => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : fallback
        };
    }

    private static int ParseUpdateMilliseconds(string? raw, SkinDocument document)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 1000;
        }

        var expanded = document.ExpandVariables(raw, null).Trim();
        var pipe = expanded.IndexOf('|');
        if (pipe >= 0)
        {
            expanded = expanded[..pipe].Trim();
        }

        var parsed = (int)Math.Round(SkinValues.ParseDouble(expanded, null, 1000));
        if (parsed < 0)
        {
            return -1;
        }

        return Math.Max(16, parsed);
    }

    private static (double Left, double Top, double Right, double Bottom) ParseFourNumbers(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
        {
            return default;
        }

        return (
            SkinValues.ParseDouble(parts[0], null, 0),
            SkinValues.ParseDouble(parts[1], null, 0),
            SkinValues.ParseDouble(parts[2], null, 0),
            SkinValues.ParseDouble(parts[3], null, 0));
    }

    private static string ResolveBackgroundImage(SkinDocument document, string value, out (int Width, int Height) size)
    {
        size = default;
        var path = document.ResolveSkinPath(value);
        if (path.Length == 0 || !File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return string.Empty;
            }

            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
            {
                return string.Empty;
            }

            size = (frame.PixelWidth, frame.PixelHeight);
            return path;
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>Names of mouse actions shared by [Rainmeter] and meters.</summary>
public static class MouseActionNames
{
    public const string LeftMouseDown = "LeftMouseDownAction";
    public const string LeftMouseUp = "LeftMouseUpAction";
    public const string LeftMouseDoubleClick = "LeftMouseDoubleClickAction";
    public const string RightMouseDown = "RightMouseDownAction";
    public const string RightMouseUp = "RightMouseUpAction";
    public const string RightMouseDoubleClick = "RightMouseDoubleClickAction";
    public const string MiddleMouseDown = "MiddleMouseDownAction";
    public const string MiddleMouseUp = "MiddleMouseUpAction";
    public const string MiddleMouseDoubleClick = "MiddleMouseDoubleClickAction";
    public const string MouseOver = "MouseOverAction";
    public const string MouseLeave = "MouseLeaveAction";
    public const string MouseScrollUp = "MouseScrollUpAction";
    public const string MouseScrollDown = "MouseScrollDownAction";
    public const string MouseScrollLeft = "MouseScrollLeftAction";
    public const string MouseScrollRight = "MouseScrollRightAction";

    public static readonly IReadOnlyList<string> All = new[]
    {
        LeftMouseDown,
        LeftMouseUp,
        LeftMouseDoubleClick,
        RightMouseDown,
        RightMouseUp,
        RightMouseDoubleClick,
        MiddleMouseDown,
        MiddleMouseUp,
        MiddleMouseDoubleClick,
        MouseOver,
        MouseLeave,
        MouseScrollUp,
        MouseScrollDown,
        MouseScrollLeft,
        MouseScrollRight
    };
}

internal static class SkinValues
{
    public static double ParseDouble(string? text, Func<string, double?>? resolve, double fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var value = text.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain))
        {
            return plain;
        }

        if (SkinExpression.TryEvaluate(value, resolve, out var evaluated))
        {
            return evaluated;
        }

        // Rainmeter permits formulas without surrounding parentheses in a few
        // options; also tolerate strings such as "12px".
        var first = FirstNumber(value);
        return first ?? fallback;
    }

    public static bool TryParseDouble(string? text, Func<string, double?>? resolve, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1];
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        return SkinExpression.TryEvaluate(trimmed, resolve, out value);
    }

    public static int ParseInt(string? text, Func<string, double?>? resolve, int fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        return (int)Math.Round(ParseDouble(trimmed, resolve, fallback));
    }

    public static double? FirstNumber(string text)
    {
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsDigit(ch) || (ch == '-' && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || text[i + 1] == '.')) || ch == '.')
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return null;
        }

        var end = start;
        var seenDot = false;
        while (end < text.Length)
        {
            var ch = text[end];
            if (char.IsDigit(ch))
            {
                end++;
            }
            else if (ch == '.' && !seenDot)
            {
                seenDot = true;
                end++;
            }
            else if ((ch == 'e' || ch == 'E') && end + 1 < text.Length)
            {
                var next = text[end + 1];
                if (char.IsDigit(next) || ((next == '+' || next == '-') && end + 2 < text.Length && char.IsDigit(text[end + 2])))
                {
                    end++;
                    if (text[end] == '+' || text[end] == '-')
                    {
                        end++;
                    }

                    continue;
                }

                break;
            }
            else
            {
                break;
            }
        }

        if (end <= start)
        {
            return null;
        }

        return double.TryParse(text[start..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}

/// <summary>Rainmeter color parser (R,G,B[,A] and hex codes).</summary>
public static class SkinColors
{
    public static MediaColor Parse(string? text, MediaColor fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var trimmed = SkinDocument.StripQuotes(text);
        if (trimmed.Length == 0)
        {
            return fallback;
        }

        // A color option can carry a trailing ",alpha" after a variable that
        // already resolved to R,G,B (for example "#TextColor#,30").
        if (trimmed.IndexOf(',') >= 0)
        {
            var parts = trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 3 or 4)
            {
                if (TryComponent(parts[0], out var r) &&
                    TryComponent(parts[1], out var g) &&
                    TryComponent(parts[2], out var b))
                {
                    var a = (byte)255;
                    if (parts.Length == 4 && !TryComponent(parts[3], out a))
                    {
                        a = 255;
                    }

                    return MediaColor.FromArgb(a, r, g, b);
                }
            }
        }

        var hex = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;
        if (hex.Length is 6 or 8 && IsHex(hex))
        {
            var r = Convert.ToByte(hex[..2], 16);
            var g = Convert.ToByte(hex.Substring(2, 2), 16);
            var b = Convert.ToByte(hex.Substring(4, 2), 16);
            var a = hex.Length == 8 ? Convert.ToByte(hex.Substring(6, 2), 16) : (byte)255;
            return MediaColor.FromArgb(a, r, g, b);
        }

        if (trimmed.StartsWith('#'))
        {
            try
            {
                return (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(trimmed);
            }
            catch
            {
                return fallback;
            }
        }

        try
        {
            var named = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(trimmed);
            return named;
        }
        catch
        {
            return fallback;
        }
    }

    private static bool TryComponent(string text, out byte value)
    {
        value = 0;
        if (byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (SkinExpression.TryEvaluate(text, null, out var evaluated) && !double.IsNaN(evaluated) && !double.IsInfinity(evaluated))
        {
            value = (byte)Math.Clamp((int)Math.Round(evaluated), 0, 255);
            return true;
        }

        return false;
    }

    private static bool IsHex(string text)
    {
        foreach (var ch in text)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }
        }

        return text.Length > 0;
    }
}
