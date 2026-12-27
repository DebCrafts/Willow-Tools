using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace WillowTools.Core.Widgets.Engine;

/// <summary>
/// A Rainmeter measure (Time, CPU, Memory, String, Calc and the plugin
/// measures used by the bundled skins). Options stay raw and are resolved at
/// evaluation time so dynamic variables and !SetOption/!SetVariable work
/// without reloading the skin.
/// </summary>
public sealed class SkinMeasure
{
    private static readonly Regex LeftoverPlaceholderPattern = new(@"%\d+", RegexOptions.Compiled);

    private readonly SkinRuntime _runtime;
    private readonly Dictionary<string, string> _raw;
    private readonly Dictionary<string, bool> _conditionStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _type;
    private readonly string _plugin;

    private int _updating;
    private double _value;
    private string? _nativeString;
    private double _lastChangeValue;
    private string _lastChangeString = string.Empty;
    private bool _hasChangeBaseline;

    private string? _substituteCacheKey;
    private List<(string Search, string Replace, bool Regex)> _substitutes = new();

    internal SkinMeasure(SkinRuntime runtime, string name, string type, IDictionary<string, string> rawOptions)
    {
        _runtime = runtime;
        Name = name;
        _type = type.Trim().ToLowerInvariant();
        _raw = new Dictionary<string, string>(rawOptions, StringComparer.OrdinalIgnoreCase);
        _plugin = GetRaw("Plugin").ToLowerInvariant();
        UpdateDivider = ResolveUpdateDivider();
        Group = GetOption("Group").Trim();
    }

    public string Name { get; }

    public string Type => _type;

    public string Plugin => _plugin;

    public string Group { get; }

    public int UpdateDivider { get; private set; }

    public double Value => _value;

    public double MinValue { get; private set; }

    public double MaxValue { get; private set; } = 1;

    public bool IsTime => _type == "time";

    public bool IsPlugin => _type == "plugin";

    public string? NativeString => _nativeString;

    public bool IsDynamic =>
        _type is not ("string") || GetBoolOption("DynamicVariables") || HasSectionVariables();

    public bool BelongsToGroup(string group)
    {
        if (string.IsNullOrWhiteSpace(group))
        {
            return false;
        }

        foreach (var part in Group.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals(group, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasOption(string key)
    {
        return _raw.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);
    }

    public string GetRaw(string key)
    {
        return _raw.TryGetValue(key, out var value) ? value : string.Empty;
    }

    public string GetOption(string key)
    {
        var raw = GetRaw(key);
        return raw.Length == 0 ? string.Empty : _runtime.Expand(raw).Trim();
    }

    public string GetExpandedRaw(string key)
    {
        var raw = GetRaw(key);
        return raw.Length == 0 ? string.Empty : _runtime.Expand(raw);
    }

    public bool GetBoolOption(string key)
    {
        var text = SkinDocument.StripQuotes(GetOption(key));
        return ParseBool(text, false);
    }

    public double GetNumberOption(string key, double fallback)
    {
        var raw = GetRaw(key);
        if (raw.Length == 0)
        {
            return fallback;
        }

        return _runtime.EvaluateNumber(_runtime.Expand(raw), fallback);
    }

    public int GetIntOption(string key, int fallback)
    {
        var raw = GetRaw(key);
        if (raw.Length == 0)
        {
            return fallback;
        }

        var expanded = SkinDocument.StripQuotes(_runtime.Expand(raw));
        if (int.TryParse(expanded, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        return (int)Math.Round(_runtime.EvaluateNumber(expanded, fallback));
    }

    internal void SetRawOption(string option, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            _raw.Remove(option);
        }
        else
        {
            _raw[option] = value;
        }

        _substituteCacheKey = null;
        if (option.Equals("UpdateDivider", StringComparison.OrdinalIgnoreCase))
        {
            UpdateDivider = ResolveUpdateDivider();
        }
    }

    public void SetOption(string option, string value)
    {
        SetRawOption(option, value);
    }

    private int ResolveUpdateDivider()
    {
        var divider = GetIntOption("UpdateDivider", _runtime.Options.DefaultUpdateDivider);
        // Any negative value means "update only once on load/refresh".
        return divider < 0 ? -1 : Math.Max(1, divider);
    }

    public void RefreshOptionCache()
    {
        UpdateDivider = ResolveUpdateDivider();
    }

    /// <summary>
    /// Evaluates the measure. Returns true when the numeric value or displayed
    /// string changed since the previous update.
    /// </summary>
    internal bool Update(bool forceChangeBaseline = false)
    {
        if (Interlocked.Exchange(ref _updating, 1) == 1)
        {
            return false;
        }

        try
        {
            var previousValue = _value;
            var previousString = _lastChangeString;
            var hadBaseline = _hasChangeBaseline;

            ComputeValue();

            _value = double.IsNaN(_value) || double.IsInfinity(_value) ? 0 : _value;
            var formatted = GetFormattedString(false, false, 1.0, 0, false, true);
            var changed = !hadBaseline || Math.Abs(_value - previousValue) > 0.0000001 ||
                          !string.Equals(formatted, previousString, StringComparison.Ordinal);

            if (hadBaseline && !forceChangeBaseline && changed)
            {
                var onChange = GetRaw("OnChangeAction");
                if (!string.IsNullOrWhiteSpace(onChange))
                {
                    _runtime.ExecuteAction(onChange, null, null, this);
                }
            }

            _lastChangeValue = _value;
            _lastChangeString = formatted;
            _hasChangeBaseline = true;

            EvaluateIfActions();
            return changed;
        }
        finally
        {
            Volatile.Write(ref _updating, 0);
        }
    }

    /// <summary>
    /// Computes the initial value for layout/dimension probing without firing
    /// OnChangeAction, IfActions or running side-effecting update logic.
    /// </summary>
    internal void PrimeForLayout()
    {
        if (_type is "plugin")
        {
            if (_plugin.Contains("recycle"))
            {
                if (!RecycleBinNative.TryQuery(out var count, out var size))
                {
                    count = 0;
                    size = 0;
                }

                var recycleType = GetOption("RecycleType");
                _value = recycleType.Equals("SIZE", StringComparison.OrdinalIgnoreCase) ? size : count;
                return;
            }

            if (_plugin.Contains("sysinfo"))
            {
                _value = 0;
                return;
            }

            if (_plugin.Contains("webparser"))
            {
                _nativeString = string.Empty;
                _value = 0;
                return;
            }

            if (_plugin.Contains("inputtext"))
            {
                _nativeString = string.Empty;
                _value = 0;
                return;
            }

            _nativeString = "0";
            _value = 0;
            return;
        }

        if (_type is "calc")
        {
            ComputeCalc();
            if (double.IsNaN(_value) || double.IsInfinity(_value))
            {
                _value = 0;
            }

            return;
        }

        ComputeValue();
        if (double.IsNaN(_value) || double.IsInfinity(_value))
        {
            _value = 0;
        }
    }

    /// <summary>
    /// Recalculates cached plugin output without performing a fresh fetch.
    /// Used after an asynchronous WebParser response arrives.
    /// </summary>
    internal void RecalculateFromCachedData()
    {
        if (Interlocked.Exchange(ref _updating, 1) == 1)
        {
            return;
        }

        try
        {
            var previousValue = _value;
            var previousString = _lastChangeString;
            var hadBaseline = _hasChangeBaseline;
            ComputeValue();
            _value = double.IsNaN(_value) || double.IsInfinity(_value) ? 0 : _value;
            var formatted = GetFormattedString(false, false, 1.0, 0, false, true);
            if (hadBaseline && (Math.Abs(_value - previousValue) > 0.0000001 ||
                                !string.Equals(formatted, previousString, StringComparison.Ordinal)))
            {
                var onChange = GetRaw("OnChangeAction");
                if (!string.IsNullOrWhiteSpace(onChange))
                {
                    _runtime.ExecuteAction(onChange, null, null, this);
                }
            }

            _lastChangeValue = _value;
            _lastChangeString = formatted;
            _hasChangeBaseline = true;
            EvaluateIfActions();
        }
        finally
        {
            Volatile.Write(ref _updating, 0);
        }
    }

    private void ComputeValue()
    {
        _nativeString = null;
        _value = 0;
        MinValue = 0;
        MaxValue = 1;

        switch (_type)
        {
            case "time":
                ComputeTime();
                break;
            case "cpu":
                _value = SystemMetrics.GetCpuPercent();
                MinValue = 0;
                MaxValue = 100;
                break;
            case "memory":
                _value = SystemMetrics.GetMemoryUsedGb();
                _nativeString = _value.ToString("0.#", CultureInfo.InvariantCulture);
                MinValue = 0;
                MaxValue = Math.Max(1, _value);
                break;
            case "string":
                ComputeString();
                break;
            case "calc":
                ComputeCalc();
                break;
            case "plugin":
                ComputePlugin();
                break;
            default:
                ComputeString();
                break;
        }

        // Explicit MinValue/MaxValue options define the range used by
        // Percentual formatting and override per-measure defaults.
        if (HasOption("MinValue"))
        {
            MinValue = GetNumberOption("MinValue", MinValue);
        }

        if (HasOption("MaxValue"))
        {
            MaxValue = GetNumberOption("MaxValue", MaxValue);
        }
    }

    private void ComputeString()
    {
        var text = GetExpandedRaw("String");
        if (text.Length > 0)
        {
            text = SkinDocument.StripQuotes(text);
        }

        _nativeString = text;
        _value = ParseLeadingNumber(text);
    }

    private void ComputeCalc()
    {
        var formula = _runtime.Expand(SkinDocument.StripQuotes(GetRaw("Formula")));
        if (string.IsNullOrWhiteSpace(formula))
        {
            formula = GetExpandedRaw("String");
        }

        if (string.IsNullOrWhiteSpace(formula) ||
            !SkinExpression.TryEvaluate(formula, _runtime.ResolveFormulaIdentifier, out var value))
        {
            _value = 0;
            return;
        }

        _value = value;
    }

    private void ComputeTime()
    {
        var format = SkinDocument.StripQuotes(GetOption("Format"));
        if (string.IsNullOrWhiteSpace(format))
        {
            format = "%H:%M:%S";
        }

        _nativeString = FormatTime(DateTime.Now, format);
        _value = 0;
    }

    private void ComputePlugin()
    {
        var plugin = _plugin;
        if (plugin.Contains("recycle"))
        {
            if (!RecycleBinNative.TryQuery(out var count, out var size))
            {
                count = 0;
                size = 0;
            }

            var recycleType = GetOption("RecycleType");
            _value = recycleType.Equals("SIZE", StringComparison.OrdinalIgnoreCase) ? size : count;
            return;
        }

        if (plugin.Contains("nowplaying"))
        {
            _runtime.NowPlayingUpdate(this, out _value, out _nativeString);
            return;
        }

        if (plugin.Contains("sysinfo"))
        {
            var sysInfoType = GetOption("SysInfoType");
            if (sysInfoType.Equals("INTERNET_CONNECTIVITY", StringComparison.OrdinalIgnoreCase))
            {
                _value = InternetNative.IsConnected() ? 1 : 0;
            }
            else if (sysInfoType.Equals("LAN_IP_ADDRESS", StringComparison.OrdinalIgnoreCase))
            {
                _nativeString = "127.0.0.1";
            }
            else
            {
                _value = 0;
            }

            return;
        }

        if (plugin.Contains("webparser"))
        {
            _runtime.WebParserUpdate(this, out _value, out _nativeString);
            return;
        }

        if (plugin.Contains("inputtext"))
        {
            _nativeString = string.Empty;
            _value = 0;
            return;
        }

        _nativeString = "0";
        _value = 0;
    }

    public void ExecutePluginCommand(string arguments)
    {
        var plugin = _plugin;
        var args = arguments.Trim();
        if (plugin.Contains("recycle"))
        {
            if (args.StartsWith("OpenBin", StringComparison.OrdinalIgnoreCase))
            {
                RecycleBinNative.Open();
            }
            else if (args.StartsWith("EmptyBin", StringComparison.OrdinalIgnoreCase))
            {
                RecycleBinNative.Empty();
            }

            _runtime.ScheduleMeasureRefresh();
            return;
        }

        if (plugin.Contains("nowplaying"))
        {
            _runtime.NowPlayingCommand(this, args);
            return;
        }

        if (plugin.Contains("webparser"))
        {
            _runtime.WebParserCommand(this, args);
            return;
        }

        if (plugin.Contains("inputtext"))
        {
            _runtime.InputTextCommand(this, args);
        }
    }

    /// <summary>
    /// Resolves a section variable value: the measure's string with default
    /// formatting and substitutes applied.
    /// </summary>
    public string GetSectionString()
    {
        return GetFormattedString(false, false, 1.0, 0, false, true);
    }

    public string GetFormattedString(
        bool autoScale,
        bool autoScaleIs1000,
        double scale,
        int numOfDecimals,
        bool percentual,
        bool scaleHasDecimal)
    {
        if (_nativeString != null)
        {
            return ApplySubstitutes(_nativeString);
        }

        var decimals = numOfDecimals != -1
            ? numOfDecimals
            : !scaleHasDecimal && (percentual || !autoScale) ? 0 : 1;
        decimals = Math.Clamp(decimals, 0, 8);

        string formatted;
        if (percentual)
        {
            var range = MaxValue - MinValue;
            var relative = range > 0.0000001
                ? (Math.Clamp(_value, MinValue, MaxValue) - MinValue) / range
                : 1.0;
            formatted = (100.0 * relative).ToString("F" + decimals, CultureInfo.InvariantCulture);
        }
        else if (autoScale)
        {
            formatted = FormatAutoScale(_value, autoScaleIs1000, decimals);
        }
        else
        {
            var value = Math.Abs(scale) > 0.0000000001 ? _value / scale : _value;
            formatted = decimals == -1
                ? FormatTrimmed(value)
                : value.ToString("F" + decimals, CultureInfo.InvariantCulture);
        }

        return ApplySubstitutes(formatted);
    }

    private static string FormatAutoScale(double value, bool use1000, int decimals)
    {
        double k = use1000 ? 1000.0 : 1024.0;
        double m = k * k;
        double g = m * k;
        double t = g * k;

        double scaled;
        string suffix;
        if (value >= t)
        {
            scaled = value / t;
            suffix = " T";
        }
        else if (value >= g)
        {
            scaled = value / g;
            suffix = " G";
        }
        else if (value >= m)
        {
            scaled = value / m;
            suffix = " M";
        }
        else if (value >= k)
        {
            scaled = value / k;
            suffix = " k";
        }
        else
        {
            scaled = value;
            suffix = " ";
        }

        return scaled.ToString("F" + decimals, CultureInfo.InvariantCulture) + suffix;
    }

    private static string FormatTrimmed(double value)
    {
        var text = value.ToString("F5", CultureInfo.InvariantCulture);
        if (text.Contains('.'))
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text.Length == 0 ? "0" : text;
    }

    private string ApplySubstitutes(string value)
    {
        EnsureSubstitutes();
        if (_substitutes.Count == 0 || value.Length == 0)
        {
            return value;
        }

        foreach (var (search, replace, isRegex) in _substitutes)
        {
            if (isRegex)
            {
                try
                {
                    var dotNetReplace = Regex.Replace(replace, @"\\([0-9])", "$$$1");
                    value = Regex.Replace(value, search, dotNetReplace);
                }
                catch
                {
                    // Invalid regular expressions in third-party skins are ignored.
                }
            }
            else if (search.Length > 0)
            {
                value = value.Replace(search, replace, StringComparison.Ordinal);
            }
        }

        return value;
    }

    private void EnsureSubstitutes()
    {
        var key = GetRaw("Substitute") + "\u0001" + GetRaw("RegExpSubstitute") +
                  "\u0001" + GetRaw("Substitue");
        if (string.Equals(key, _substituteCacheKey, StringComparison.Ordinal))
        {
            return;
        }

        _substituteCacheKey = key;
        var useRegex = GetBoolOption("RegExpSubstitute");
        var substitute = GetRaw("Substitute");
        if (string.IsNullOrWhiteSpace(substitute))
        {
            // A couple of skins carry the historical "Substitue" typo; ignore it
            // just like Rainmeter does, but keep parsing clean.
            _substitutes = new List<(string, string, bool)>();
            return;
        }

        var expanded = _runtime.Expand(substitute);
        _substitutes = ParseSubstitutes(expanded)
            .Select(pair => (pair.Key, pair.Value, useRegex))
            .ToList();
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
            while (index < length && (char.IsWhiteSpace(text[index]) || text[index] == ',' || text[index] == '\n' || text[index] == '\r'))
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

    private void EvaluateIfActions()
    {
        // IfAbove / IfLess / IfEqual / IfBetween (with optional numeric suffixes).
        for (var slot = 1; slot <= 20; slot++)
        {
            var suffix = slot == 1 ? string.Empty : slot.ToString(CultureInfo.InvariantCulture);

            EvaluateNumericCondition(
                "IfAbove" + suffix,
                GetNumberOption("IfAboveValue" + suffix, 0),
                (value, threshold) => value > threshold);

            EvaluateNumericCondition(
                "IfLess" + suffix,
                GetNumberOption("IfLessValue" + suffix, 0),
                (value, threshold) => value < threshold);

            EvaluateNumericCondition(
                "IfEqual" + suffix,
                GetNumberOption("IfEqualValue" + suffix, 0),
                (value, threshold) => Math.Abs(value - threshold) <= 0.0001);

            EvaluateNumericCondition(
                "IfBetween" + suffix,
                GetNumberOption("IfBetweenValue1" + suffix, 0),
                (value, _) =>
                {
                    var v1 = GetNumberOption("IfBetweenValue1" + suffix, 0);
                    var v2 = GetNumberOption("IfBetweenValue2" + suffix, 0);
                    var low = Math.Min(v1, v2);
                    var high = Math.Max(v1, v2);
                    return value >= low - 0.0001 && value <= high + 0.0001;
                });
        }

        var conditionMode = GetBoolOption("IfConditionMode");
        for (var slot = 1; slot <= 20; slot++)
        {
            var suffix = slot == 1 ? string.Empty : slot.ToString(CultureInfo.InvariantCulture);
            var conditionRaw = GetRaw("IfCondition" + suffix);
            if (string.IsNullOrWhiteSpace(conditionRaw))
            {
                if (slot == 1)
                {
                    continue;
                }

                continue;
            }

            var condition = _runtime.Expand(conditionRaw);
            var isTrue = SkinExpression.TryEvaluateBool(condition, _runtime.ResolveFormulaIdentifier, false);
            var stateKey = "IfCondition" + suffix;
            _conditionStates.TryGetValue(stateKey, out var previous);
            var hadPrevious = _conditionStates.ContainsKey(stateKey);
            _conditionStates[stateKey] = isTrue;

            if (isTrue)
            {
                if (conditionMode || !hadPrevious || !previous)
                {
                    var action = GetRaw("IfTrueAction" + suffix);
                    if (!string.IsNullOrWhiteSpace(action))
                    {
                        _runtime.ExecuteAction(action, null, null, this);
                    }
                }
            }
            else if (conditionMode || !hadPrevious || previous)
            {
                var action = GetRaw("IfFalseAction" + suffix);
                if (!string.IsNullOrWhiteSpace(action))
                {
                    _runtime.ExecuteAction(action, null, null, this);
                }
            }
        }
    }

    private void EvaluateNumericCondition(string optionPrefix, double threshold, Func<double, double, bool> test)
    {
        var action = GetRaw(optionPrefix + "Action");
        if (string.IsNullOrWhiteSpace(action))
        {
            return;
        }

        var isTrue = test(_value, threshold);
        var stateKey = optionPrefix;
        var hadPrevious = _conditionStates.TryGetValue(stateKey, out var previous);
        _conditionStates[stateKey] = isTrue;
        if (isTrue && (!hadPrevious || !previous))
        {
            _runtime.ExecuteAction(action, null, null, this);
        }
    }

    internal void ResetChangeBaseline()
    {
        _hasChangeBaseline = false;
    }

    private static bool ParseBool(string text, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return SkinExpression.TryEvaluate(text, null, out var number) ? Math.Abs(number) > 0.000001 : fallback;
    }

    private bool HasSectionVariables()
    {
        foreach (var value in _raw.Values)
        {
            if (value.Contains('[') && value.Contains(']'))
            {
                return true;
            }
        }

        return false;
    }

    private double ParseLeadingNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        return SkinValues.FirstNumber(text) ?? 0;
    }

    private static string FormatTime(DateTime now, string format)
    {
        var builder = new StringBuilder(format.Length + 16);
        for (var i = 0; i < format.Length; i++)
        {
            var ch = format[i];
            if (ch != '%' || i + 1 >= format.Length)
            {
                builder.Append(ch);
                continue;
            }

            i++;
            var noPadding = false;
            if (format[i] == '#' && i + 1 < format.Length)
            {
                noPadding = true;
                i++;
            }

            var spec = format[i];
            switch (spec)
            {
                case '%':
                    builder.Append('%');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'H':
                    builder.Append(noPadding ? now.Hour.ToString(CultureInfo.InvariantCulture) : now.Hour.ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'I':
                {
                    var hour = now.Hour % 12;
                    if (hour == 0)
                    {
                        hour = 12;
                    }

                    builder.Append(noPadding ? hour.ToString(CultureInfo.InvariantCulture) : hour.ToString("00", CultureInfo.InvariantCulture));
                    break;
                }
                case 'l':
                {
                    var hour = now.Hour % 12;
                    if (hour == 0)
                    {
                        hour = 12;
                    }

                    builder.Append(hour.ToString(CultureInfo.InvariantCulture));
                    break;
                }
                case 'M':
                    builder.Append(noPadding ? now.Minute.ToString(CultureInfo.InvariantCulture) : now.Minute.ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'S':
                    builder.Append(noPadding ? now.Second.ToString(CultureInfo.InvariantCulture) : now.Second.ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'p':
                    builder.Append(now.ToString("tt", CultureInfo.CurrentCulture));
                    break;
                case 'P':
                    builder.Append(now.ToString("tt", CultureInfo.CurrentCulture).ToLowerInvariant());
                    break;
                case 'd':
                    builder.Append(noPadding ? now.Day.ToString(CultureInfo.InvariantCulture) : now.Day.ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'e':
                    builder.Append(now.Day.ToString(CultureInfo.InvariantCulture).PadLeft(2, ' '));
                    break;
                case 'm':
                    builder.Append(noPadding ? now.Month.ToString(CultureInfo.InvariantCulture) : now.Month.ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'Y':
                    builder.Append(now.Year.ToString("0000", CultureInfo.InvariantCulture));
                    break;
                case 'y':
                    builder.Append((now.Year % 100).ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'A':
                    builder.Append(now.ToString("dddd", CultureInfo.CurrentCulture));
                    break;
                case 'a':
                    builder.Append(now.ToString("ddd", CultureInfo.CurrentCulture));
                    break;
                case 'B':
                    builder.Append(now.ToString("MMMM", CultureInfo.CurrentCulture));
                    break;
                case 'b':
                case 'h':
                    builder.Append(now.ToString("MMM", CultureInfo.CurrentCulture));
                    break;
                case 'j':
                    builder.Append(now.DayOfYear.ToString(noPadding ? "0" : "000", CultureInfo.InvariantCulture));
                    break;
                case 'w':
                    builder.Append(((int)now.DayOfWeek).ToString(CultureInfo.InvariantCulture));
                    break;
                case 'u':
                {
                    var dow = (int)now.DayOfWeek;
                    builder.Append((dow == 0 ? 7 : dow).ToString(CultureInfo.InvariantCulture));
                    break;
                }
                case 'C':
                    builder.Append((now.Year / 100).ToString("00", CultureInfo.InvariantCulture));
                    break;
                case 'F':
                    builder.Append(now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    break;
                case 'R':
                    builder.Append(now.ToString("HH:mm", CultureInfo.InvariantCulture));
                    break;
                case 'T':
                    builder.Append(now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                    break;
                case 'c':
                    builder.Append(now.ToString("g", CultureInfo.CurrentCulture));
                    break;
                case 'x':
                    builder.Append(now.ToString("d", CultureInfo.CurrentCulture));
                    break;
                case 'X':
                    builder.Append(now.ToString("T", CultureInfo.CurrentCulture));
                    break;
                case 'z':
                case 'Z':
                    builder.Append(TimeZoneInfo.Local.StandardName);
                    break;
                default:
                    builder.Append('%');
                    if (noPadding)
                    {
                        builder.Append('#');
                    }

                    builder.Append(spec);
                    break;
            }
        }

        return builder.ToString();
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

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

    public static void Open()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe")
            {
                Arguments = "shell:RecycleBinFolder",
                UseShellExecute = true
            });
        }
        catch
        {
            // Opening the recycle bin is best-effort.
        }
    }

    public static void Empty()
    {
        try
        {
            SHEmptyRecycleBin(IntPtr.Zero, null, 0);
        }
        catch
        {
            // Emptying is best-effort.
        }
    }
}

internal static class InternetNative
{
    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetGetConnectedState(out int description, int reservedValue);

    private static DateTime _lastCheck = DateTime.MinValue;
    private static bool _lastResult = true;

    public static bool IsConnected()
    {
        // The connectivity API is synchronous but cheap; cache briefly for
        // multi-second update cycles.
        if (DateTime.UtcNow - _lastCheck < TimeSpan.FromMilliseconds(500))
        {
            return _lastResult;
        }

        try
        {
            _lastResult = InternetGetConnectedState(out _, 0);
        }
        catch
        {
            _lastResult = true;
        }

        _lastCheck = DateTime.UtcNow;
        return _lastResult;
    }
}
