using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace WillowTools.Core.Widgets.Rainmeter;

public sealed class RainmeterMeasure
{
    private readonly RainmeterSkin _skin;
    private readonly string _type;
    private readonly string _plugin;
    private readonly Dictionary<string, string> _options;
    private readonly List<(string Search, string Replace, bool Regex)> _substitutes;
    private int _evaluating;

    public RainmeterMeasure(
        string name,
        string type,
        Dictionary<string, string> resolvedOptions,
        RainmeterSkin skin)
    {
        Name = name;
        _type = type.Trim().ToLowerInvariant();
        _options = resolvedOptions;
        _skin = skin;
        _plugin = Get("Plugin");
        var useRegex = GetBool("RegExpSubstitute");
        _substitutes = ParseSubstitutes(Get("Substitute"))
            .Select(pair => (pair.Key, pair.Value, useRegex))
            .ToList();
    }

    public string Name { get; }

    public string Type => _type;

    public bool IsDynamic => _type is "time" or "cpu" or "memory" or "calc" or "plugin";

    public string Evaluate()
    {
        // Guard against cyclic Calc formulas.
        if (Interlocked.Exchange(ref _evaluating, 1) == 1)
        {
            return "0";
        }

        try
        {
            var value = _type switch
            {
                "time" => EvaluateTime(),
                "cpu" => SystemMetrics.GetCpuPercent().ToString("0", CultureInfo.InvariantCulture),
                "memory" => SystemMetrics.GetMemoryUsedGb().ToString("0.#", CultureInfo.InvariantCulture),
                "string" => Get("String"),
                "calc" => EvaluateCalc(),
                "plugin" => EvaluatePlugin(),
                _ => Get("String")
            };

            return ApplySubstitutes(value ?? string.Empty);
        }
        catch
        {
            return "0";
        }
        finally
        {
            Volatile.Write(ref _evaluating, 0);
        }
    }

    private string EvaluateTime()
    {
        var format = StripQuotes(Get("Format"));
        if (string.IsNullOrWhiteSpace(format))
        {
            format = "%H:%M:%S";
        }

        var dotNetFormat = ConvertTimeFormat(format);
        try
        {
            return DateTime.Now.ToString(dotNetFormat, CultureInfo.CurrentCulture);
        }
        catch
        {
            return DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        }
    }

    private string EvaluateCalc()
    {
        var formula = _skin.ResolveSectionReferences(Get("Formula"));
        if (string.IsNullOrWhiteSpace(formula))
        {
            formula = Get("String");
        }

        if (string.IsNullOrWhiteSpace(formula) ||
            !RainmeterExpression.TryEvaluate(formula, name => _skin.GetMeasureNumeric(name), out var value))
        {
            return "0";
        }

        var decimalsText = Get("NumOfDecimals");
        if (int.TryParse(decimalsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decimals) &&
            decimals is >= 0 and <= 8)
        {
            return value.ToString("F" + decimals, CultureInfo.InvariantCulture);
        }

        return Math.Abs(value - Math.Round(value)) < 0.0000001
            ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    private string EvaluatePlugin()
    {
        var plugin = _plugin.ToLowerInvariant();
        if (plugin.Contains("recycle"))
        {
            var recycleType = Get("RecycleType");
            if (!RecycleBinNative.TryQuery(out var count, out var size))
            {
                return "0";
            }

            return recycleType.Equals("SIZE", StringComparison.OrdinalIgnoreCase)
                ? size.ToString(CultureInfo.InvariantCulture)
                : count.ToString(CultureInfo.InvariantCulture);
        }

        if (plugin.Contains("nowplaying"))
        {
            var playerType = Get("PlayerType").ToUpperInvariant();
            return playerType switch
            {
                "STATE" => "0",
                "DURATION" or "POSITION" => "0:00",
                "PROGRESS" or "VOLUME" or "RATING" or "BITRATE" or "TRACK" or "NUMBER" => "0",
                _ => string.Empty
            };
        }

        if (plugin.Contains("sysinfo"))
        {
            var sysInfoType = Get("SysInfoType");
            return sysInfoType.Equals("INTERNET_CONNECTIVITY", StringComparison.OrdinalIgnoreCase)
                ? "1"
                : "0";
        }

        if (plugin.Contains("webparser"))
        {
            return "—";
        }

        if (plugin.Contains("inputtext"))
        {
            return string.Empty;
        }

        return "0";
    }

    private string ApplySubstitutes(string value)
    {
        foreach (var (search, replace, isRegex) in _substitutes)
        {
            if (isRegex)
            {
                try
                {
                    // Rainmeter regex replacements use \1 for capture groups.
                    var dotNetReplace = Regex.Replace(replace, @"\\([0-9])", "$$$1");
                    value = Regex.Replace(value, search, dotNetReplace);
                }
                catch
                {
                    // Ignore invalid regular expressions in third-party skins.
                }
            }
            else
            {
                value = value.Replace(search, replace, StringComparison.Ordinal);
            }
        }

        return value;
    }

    private string Get(string key) => _options.TryGetValue(key, out var value) ? value.Trim() : string.Empty;

    private bool GetBool(string key)
    {
        var value = Get(key);
        if (bool.TryParse(value, out var parsed))
        {
            return parsed;
        }

        if (RainmeterExpression.TryEvaluate(StripQuotes(value), _ => null, out var number))
        {
            return Math.Abs(number) > 0.000001;
        }

        return false;
    }

    private static string StripQuotes(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            return value[1..^1].Replace("\"\"", "\"");
        }

        return value;
    }

    private static List<KeyValuePair<string, string>> ParseSubstitutes(string text)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var index = 0;
        var length = text.Length;

        string? ReadToken(char stop1, char stop2)
        {
            while (index < length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index >= length)
            {
                return null;
            }

            if (text[index] == '"')
            {
                index++;
                var builder = new StringBuilder();
                while (index < length)
                {
                    if (text[index] == '"')
                    {
                        if (index + 1 < length && text[index + 1] == '"')
                        {
                            builder.Append('"');
                            index += 2;
                            continue;
                        }

                        index++;
                        break;
                    }

                    builder.Append(text[index++]);
                }

                return builder.ToString();
            }

            var start = index;
            while (index < length && text[index] != stop1 && text[index] != stop2)
            {
                index++;
            }

            return text[start..index].Trim();
        }

        while (index < length)
        {
            while (index < length && (char.IsWhiteSpace(text[index]) || text[index] == ','))
            {
                index++;
            }

            if (index >= length)
            {
                break;
            }

            var search = ReadToken(':', ',');
            while (index < length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index >= length || text[index] != ':')
            {
                while (index < length && text[index] != ',')
                {
                    index++;
                }

                continue;
            }

            index++;
            var replace = ReadToken(',', '\0');
            while (index < length && text[index] != ',')
            {
                index++;
            }

            if (search != null && replace != null)
            {
                result.Add(new KeyValuePair<string, string>(search, replace));
            }
        }

        return result;
    }

    /// <summary>
    /// Converts a Rainmeter strftime-style Time format to a .NET date format.
    /// </summary>
    private static string ConvertTimeFormat(string format)
    {
        var result = new StringBuilder(format.Length + 8);
        for (var i = 0; i < format.Length; i++)
        {
            var ch = format[i];
            if (ch != '%' || i + 1 >= format.Length)
            {
                result.Append(ch);
                continue;
            }

            i++;
            var noPadding = false;
            if (format[i] == '#' && i + 1 < format.Length)
            {
                noPadding = true;
                i++;
            }

            var specifier = format[i];
            string? replacement = specifier switch
            {
                'H' => noPadding ? "H" : "HH",
                'I' => noPadding ? "h" : "hh",
                'M' => noPadding ? "m" : "mm",
                'S' => noPadding ? "s" : "ss",
                'p' => "tt",
                'd' => noPadding ? "d" : "dd",
                'm' => noPadding ? "M" : "MM",
                'Y' => "yyyy",
                'y' => "yy",
                'A' => "dddd",
                'a' => "ddd",
                'B' => "MMMM",
                'b' => "MMM",
                'j' => "dayofyear",
                '%' => "%",
                'n' => "\n",
                't' => "\t",
                _ => null
            };

            if (specifier == 'j')
            {
                result.Append(DateTime.Now.DayOfYear.ToString("0", CultureInfo.InvariantCulture));
            }
            else if (replacement != null)
            {
                result.Append(replacement);
            }
            else
            {
                result.Append('%');
                if (noPadding)
                {
                    result.Append('#');
                }

                result.Append(specifier);
            }
        }

        return result.ToString();
    }
}

internal static class RecycleBinNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    public static bool TryQuery(out long itemCount, out long sizeBytes)
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
            {
                itemCount = info.i64NumItems;
                sizeBytes = info.i64Size;
                return true;
            }
        }
        catch
        {
            // Shell API is best-effort.
        }

        itemCount = 0;
        sizeBytes = 0;
        return false;
    }
}
