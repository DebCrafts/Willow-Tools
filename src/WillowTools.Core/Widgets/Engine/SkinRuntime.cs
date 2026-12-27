using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;

namespace WillowTools.Core.Widgets.Engine;

/// <summary>
/// A live, running Rainmeter skin: owns measures, meters, dynamic variables,
/// the update counter, the bang interpreter and all skin actions. The window
/// host provides only the layered window and event plumbing via ISkinHost.
/// </summary>
public sealed class SkinRuntime : IDisposable
{
    private static readonly Regex SectionReferencePattern = new(@"\[([^\[\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex MouseDollarPattern = new(@"\$Mouse(X|Y)(:%?)\$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WebRegexFlagsPattern = new(@"^\(\?([imsxU]+)\)", RegexOptions.Compiled);
    private static readonly Regex UngreedyStarPattern = new(@"(?<!\\)\.\*(?!\?)", RegexOptions.Compiled);
    private static readonly Regex UngreedyPlusPattern = new(@"(?<!\\)\.\+(?!\?)", RegexOptions.Compiled);
    private static readonly Regex FirstWhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    private static readonly HttpClient WebClient = CreateWebClient();

    private readonly Dictionary<string, SkinMeasure> _measures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SkinMeasure> _measureList = new();
    private readonly Dictionary<string, SkinMeter> _meters = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SkinMeter> _meterList = new();
    private readonly Dictionary<string, string> _variableOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WebParserState> _webParsers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SynchronizationContext? _syncContext = SynchronizationContext.Current;

    private readonly ISkinHost _host;
    private long _updateCounter;
    private bool _activated;
    private bool _disposed;
    private bool _closeActionExecuted;
    private int _expandDepth;
    private int _actionDepth;
    private int _layoutDepth;
    private bool _batchDirty;
    private bool _immediateUpdateScheduled;

    public SkinRuntime(SkinDocument document, ISkinHost host)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        Options = SkinOptions.Parse(document);
        FontsDirectory = Directory.Exists(Path.Combine(document.ResourcesDirectory, "Fonts"))
            ? Path.Combine(document.ResourcesDirectory, "Fonts")
            : null;

        BuildMeasures();
        BuildMeters();
        RefreshLayout();
    }

    public SkinDocument Document { get; }

    public SkinOptions Options { get; }

    public string? FontsDirectory { get; }

    public IReadOnlyDictionary<string, SkinMeasure> Measures => _measures;

    public IReadOnlyDictionary<string, SkinMeter> Meters => _meters;

    /// <summary>Meters in skin section order (matching Rainmeter's z-order).</summary>
    public IReadOnlyList<SkinMeter> MeterOrder => _meterList;

    public double SurfaceWidth { get; private set; } = 8;

    public double SurfaceHeight { get; private set; } = 8;

    /// <summary>Amount subtracted from raw coordinates when normalizing the skin bounds.</summary>
    public double ContentOffsetX { get; private set; }

    public double ContentOffsetY { get; private set; }

    /// <summary>
    /// Computes the natural skin size for import/library metadata without
    /// activating timers or running any actions.
    /// </summary>
    public static (double Width, double Height) MeasureSkinSize(string iniPath)
    {
        return MeasureSkinSize(SkinDocument.Load(iniPath));
    }

    public static (double Width, double Height) MeasureSkinSize(SkinDocument document)
    {
        using var runtime = new SkinRuntime(document, LayoutOnlySkinHost.Instance);
        foreach (var measure in runtime._measureList)
        {
            measure.PrimeForLayout();
        }

        runtime.RefreshLayout();
        return (runtime.SurfaceWidth, runtime.SurfaceHeight);
    }

    public int UpdateIntervalMilliseconds =>
        Options.UpdateMilliseconds < 0 ? int.MaxValue : Math.Max(16, Options.UpdateMilliseconds);

    public bool IsDisposed => _disposed;

    /// <summary>Raised whenever layout, text or visibility changed and the host should redraw/resize.</summary>
    public event Action? StateChanged;

    /// <summary>Raised when the host should perform an update as soon as possible (plugin commands etc.).</summary>
    public event Action? ImmediateUpdateRequested;

    /// <summary>Raised when an InputText measure asks the host to show its edit overlay.</summary>
    public event Action<SkinMeasure, string>? InputRequested;

    private static HttpClient CreateWebClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) WillowTools/1.0");
        }
        catch
        {
            // Header validation is best-effort.
        }

        return client;
    }

    private void BuildMeasures()
    {
        foreach (var sectionName in Document.SectionOrder)
        {
            if (sectionName.Equals("Rainmeter", StringComparison.OrdinalIgnoreCase) ||
                sectionName.Equals("Variables", StringComparison.OrdinalIgnoreCase) ||
                sectionName.Equals("Metadata", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var section = Document.GetSection(sectionName);
            if (section == null)
            {
                continue;
            }

            if (!section.TryGetValue("Measure", out var measureType) || string.IsNullOrWhiteSpace(measureType))
            {
                continue;
            }

            var raw = new Dictionary<string, string>(section, StringComparer.OrdinalIgnoreCase);
            var measure = new SkinMeasure(this, sectionName, measureType.Trim(), raw);
            _measures[sectionName] = measure;
            _measureList.Add(measure);
        }
    }

    private void BuildMeters()
    {
        foreach (var sectionName in Document.SectionOrder)
        {
            if (sectionName.Equals("Rainmeter", StringComparison.OrdinalIgnoreCase) ||
                sectionName.Equals("Variables", StringComparison.OrdinalIgnoreCase) ||
                sectionName.Equals("Metadata", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var section = Document.GetSection(sectionName);
            if (section == null)
            {
                continue;
            }

            if (!section.TryGetValue("Meter", out var meterType) || string.IsNullOrWhiteSpace(meterType))
            {
                continue;
            }

            var kind = meterType.Trim().ToLowerInvariant() switch
            {
                "string" => SkinMeterKind.String,
                "image" => SkinMeterKind.Image,
                "shape" => SkinMeterKind.Shape,
                _ => SkinMeterKind.Unsupported
            };

            var raw = new Dictionary<string, string>(section, StringComparer.OrdinalIgnoreCase);
            var meter = new SkinMeter(this, sectionName, kind, raw);
            _meters[sectionName] = meter;
            _meterList.Add(meter);
        }
    }

    // ---- Activation / ticking ----

    public void Activate()
    {
        if (_activated || _disposed)
        {
            return;
        }

        _activated = true;
        _updateCounter = 1;
        foreach (var measure in _measureList)
        {
            measure.Update(forceChangeBaseline: true);
        }

        RefreshLayout();
        if (!string.IsNullOrWhiteSpace(Options.OnRefreshAction))
        {
            ExecuteAction(Options.OnRefreshAction, null, null, null);
        }

        RefreshLayout();
        RaiseStateChanged();
    }

    /// <summary>Runs one normal update tick of the skin.</summary>
    public void UpdateTick()
    {
        if (_disposed || !_activated)
        {
            return;
        }

        _updateCounter++;
        foreach (var measure in _measureList)
        {
            var divider = measure.UpdateDivider;
            if (divider <= 0)
            {
                continue;
            }

            if (_updateCounter % divider == 0)
            {
                measure.Update();
            }
        }

        RefreshLayout();
        if (!string.IsNullOrWhiteSpace(Options.OnUpdateAction))
        {
            ExecuteAction(Options.OnUpdateAction, null, null, null);
        }

        RaiseStateChanged();
    }

    public void UpdateMeasureNow(string name)
    {
        if (_measures.TryGetValue(name, out var measure))
        {
            measure.Update();
            RefreshLayout();
            RaiseStateChanged();
        }
    }

    public void UpdateAllMeasuresNow()
    {
        foreach (var measure in _measureList)
        {
            measure.Update();
        }

        RefreshLayout();
        RaiseStateChanged();
    }

    internal void ScheduleMeasureRefresh()
    {
        if (_disposed)
        {
            return;
        }

        if (_immediateUpdateScheduled)
        {
            return;
        }

        _immediateUpdateScheduled = true;
        PostToUi(() =>
        {
            _immediateUpdateScheduled = false;
            if (_disposed)
            {
                return;
            }

            ImmediateUpdateRequested?.Invoke();
        });
    }

    // ---- Variable / section / measure expansion ----

    public bool TryGetVariable(string name, out string value)
    {
        if (_variableOverrides.TryGetValue(name, out value!))
        {
            return true;
        }

        return Document.TryGetVariable(name, out value!);
    }

    /// <summary>Expands #variables#, built-ins and [Section] variables.</summary>
    public string Expand(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        if (_expandDepth > 12)
        {
            return input;
        }

        _expandDepth++;
        try
        {
            var text = Document.ExpandVariables(input, name =>
            {
                if (_variableOverrides.TryGetValue(name, out var overrideValue))
                {
                    return overrideValue;
                }

                return null;
            });

            if (text.IndexOf('[') >= 0)
            {
                text = SectionReferencePattern.Replace(text, match =>
                {
                    var inner = match.Groups[1].Value.Trim();
                    if (inner.Length == 0 || inner[0] == '!' || inner[0] == '"' ||
                        inner.IndexOf(' ') >= 0 || inner.IndexOf('\n') >= 0 || inner.IndexOf('\r') >= 0)
                    {
                        return match.Value;
                    }

                    var colon = inner.IndexOf(':');
                    var name = colon >= 0 ? inner[..colon].Trim() : inner;
                    if (name.Length == 0)
                    {
                        return match.Value;
                    }

                    if (_measures.TryGetValue(name, out var measure))
                    {
                        return measure.GetSectionString();
                    }

                    return match.Value;
                });
            }

            return text;
        }
        finally
        {
            _expandDepth--;
        }
    }

    /// <summary>Expands only variables (leaves [Section] references intact).</summary>
    public string ExpandVariablesOnly(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        if (_expandDepth > 12)
        {
            return input;
        }

        _expandDepth++;
        try
        {
            return Document.ExpandVariables(input, name =>
            {
                if (_variableOverrides.TryGetValue(name, out var overrideValue))
                {
                    return overrideValue;
                }

                return null;
            });
        }
        finally
        {
            _expandDepth--;
        }
    }

    internal SkinMeasure? GetMeasure(string name)
    {
        return _measures.TryGetValue(name.Trim(), out var measure) ? measure : null;
    }

    public double? ResolveFormulaIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return null;
        }

        var name = identifier.Trim();
        if (_measures.TryGetValue(name, out var measure))
        {
            return measure.Value;
        }

        return null;
    }

    public double EvaluateNumber(string? text, double fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var cleaned = SkinDocument.StripQuotes(text.Trim());
        if (cleaned.Length == 0)
        {
            return fallback;
        }

        if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain))
        {
            return plain;
        }

        if (SkinExpression.TryEvaluate(cleaned, ResolveFormulaIdentifier, out var evaluated))
        {
            return evaluated;
        }

        var first = SkinValues.FirstNumber(cleaned);
        return first ?? fallback;
    }


    public string ResolveSkinPath(string? path)
    {
        return Document.ResolveSkinPath(path ?? string.Empty);
    }

    // ---- Layout ----

    internal void RefreshLayout()
    {
        if (_layoutDepth > 0)
        {
            return;
        }

        _layoutDepth++;
        try
        {
            MeterBox? previous = null;
            double? minLeft = null;
            double? minTop = null;
            double? maxRight = null;
            double? maxBottom = null;

            foreach (var meter in _meterList)
            {
                var result = meter.PrepareLayout(previous);
                previous = result.Box;
                if (result.IncludeBounds)
                {
                    var right = result.Left + result.Width;
                    var bottom = result.Top + result.Height;
                    minLeft = minLeft.HasValue ? Math.Min(minLeft.Value, result.Left) : result.Left;
                    minTop = minTop.HasValue ? Math.Min(minTop.Value, result.Top) : result.Top;
                    maxRight = maxRight.HasValue ? Math.Max(maxRight.Value, right) : right;
                    maxBottom = maxBottom.HasValue ? Math.Max(maxBottom.Value, bottom) : bottom;
                }
            }

            var offsetLeft = minLeft ?? 0;
            var offsetTop = minTop ?? 0;
            ContentOffsetX = offsetLeft;
            ContentOffsetY = offsetTop;
            var boundsWidth = (maxRight ?? 0) - offsetLeft;
            var boundsHeight = (maxBottom ?? 0) - offsetTop;

            foreach (var meter in _meterList)
            {
                meter.ApplyOffset(-offsetLeft, -offsetTop);
            }

            var width = Math.Max(1, boundsWidth + 8);
            var height = Math.Max(1, boundsHeight + 8);

            var margins = Options.BackgroundMargins;
            width = Math.Max(width, Math.Max(0, margins.Left)) + Math.Max(0, margins.Right);
            height = Math.Max(height, Math.Max(0, margins.Top)) + Math.Max(0, margins.Bottom);

            var bgSize = Options.BackgroundImageSize;
            if (Options.BackgroundMode is 0 or 3 or 4 && bgSize.Width > 0 && bgSize.Height > 0)
            {
                if (Options.BackgroundMode == 0)
                {
                    width = bgSize.Width;
                    height = bgSize.Height;
                }
                else
                {
                    width = Math.Max(width, bgSize.Width);
                    height = Math.Max(height, bgSize.Height);
                }
            }

            SurfaceWidth = Math.Max(1, width);
            SurfaceHeight = Math.Max(1, height);
        }
        finally
        {
            _layoutDepth--;
        }
    }

    /// <summary>Returns the topmost visible meter containing the point, or null.</summary>
    public SkinMeter? HitTest(double x, double y)
    {
        for (var i = _meterList.Count - 1; i >= 0; i--)
        {
            var meter = _meterList[i];
            if (!meter.IsVisible)
            {
                continue;
            }

            if (x >= meter.X && x < meter.X + meter.Width && y >= meter.Y && y < meter.Y + meter.Height)
            {
                return meter;
            }
        }

        return null;
    }

    public SkinMeter? GetMeter(string name)
    {
        return _meters.TryGetValue(name.Trim(), out var meter) ? meter : null;
    }

    public SkinMeasure? GetMeasureByName(string name)
    {
        return _measures.TryGetValue(name.Trim(), out var measure) ? measure : null;
    }

    // ---- Mouse actions ----

    public string GetMouseAction(string optionName, SkinMeter? hitMeter)
    {
        if (hitMeter != null)
        {
            var meterAction = hitMeter.GetAction(optionName);
            if (!string.IsNullOrWhiteSpace(meterAction))
            {
                return meterAction;
            }
        }

        return Options.GetAction(optionName);
    }

    public bool HandleMouseAction(string optionName, SkinMeter? hitMeter, double localX, double localY)
    {
        if (_disposed)
        {
            return false;
        }

        SkinMeter? owner = null;
        var action = string.Empty;
        if (hitMeter != null)
        {
            var meterAction = hitMeter.GetAction(optionName);
            if (!string.IsNullOrWhiteSpace(meterAction))
            {
                action = meterAction;
                owner = hitMeter;
            }
        }

        if (action.Length == 0)
        {
            action = Options.GetAction(optionName);
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            return false;
        }

        double targetX = 0;
        double targetY = 0;
        double targetWidth = SurfaceWidth;
        double targetHeight = SurfaceHeight;
        if (owner != null)
        {
            targetX = owner.X;
            targetY = owner.Y;
            targetWidth = owner.Width;
            targetHeight = owner.Height;
        }

        var info = new MouseEventInfo
        {
            ScreenX = localX,
            ScreenY = localY,
            LocalX = localX,
            LocalY = localY,
            TargetX = targetX,
            TargetY = targetY,
            TargetWidth = targetWidth,
            TargetHeight = targetHeight
        };

        ExecuteAction(action, info, owner, null);
        return true;
    }

    // ---- Measure plugin helpers ----

    internal void NowPlayingUpdate(SkinMeasure measure, out double value, out string? nativeString)
    {
        value = 0;
        var playerType = measure.GetOption("PlayerType").ToUpperInvariant();
        nativeString = playerType switch
        {
            "STATE" => "0",
            "DURATION" or "POSITION" => "0:00",
            "PROGRESS" or "VOLUME" or "RATING" or "BITRATE" or "TRACK" or "NUMBER" => "0",
            _ => string.Empty
        };
    }

    internal void NowPlayingCommand(SkinMeasure measure, string args)
    {
        var command = args.Trim();
        if (command.Length == 0)
        {
            return;
        }

        var space = command.IndexOf(' ');
        var first = space >= 0 ? command[..space] : command;
        var rest = space >= 0 ? command[(space + 1)..].Trim() : string.Empty;
        switch (first.ToLowerInvariant())
        {
            case "previous":
            case "prev":
                SendMediaKey(0xB1);
                break;
            case "next":
                SendMediaKey(0xB0);
                break;
            case "playpause":
            case "play":
            case "pause":
            case "stop":
                SendMediaKey(0xB3);
                break;
            case "setposition":
                // Seeking is not supported without a media session.
                break;
            default:
                _ = rest;
                break;
        }

        ScheduleMeasureRefresh();
    }

    private static void SendMediaKey(byte virtualKey)
    {
        try
        {
            keybd_event(virtualKey, 0, 0, UIntPtr.Zero);
            keybd_event(virtualKey, 0, 2, UIntPtr.Zero);
        }
        catch
        {
            // Media keys are best-effort.
        }
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    internal void WebParserUpdate(SkinMeasure measure, out double value, out string? nativeString)
    {
        value = 0;
        nativeString = string.Empty;

        var rawUrl = measure.GetRaw("Url");
        var url = SkinDocument.StripQuotes(ExpandVariablesOnly(rawUrl)).Trim();
        if (url.Length == 0)
        {
            return;
        }

        if (url[0] == '[' && url[^1] == ']')
        {
            var parentName = url[1..^1].Trim();
            var index = measure.HasOption("StringIndex") ? measure.GetIntOption("StringIndex", 1) : 1;
            if (_webParsers.TryGetValue(parentName, out var parent) && parent.Matches != null)
            {
                if (index >= 0 && index < parent.Matches.Count)
                {
                    nativeString = parent.Matches[index];
                }
            }

            if (double.TryParse(nativeString, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                value = number;
            }

            return;
        }

        var key = measure.Name;
        if (!_webParsers.TryGetValue(key, out var state))
        {
            state = new WebParserState();
            _webParsers[key] = state;
        }

        var patternRaw = SkinDocument.StripQuotes(ExpandVariablesOnly(measure.GetRaw("RegExp"))).Trim();
        if (!string.Equals(state.Url, url, StringComparison.Ordinal) ||
            !string.Equals(state.PatternRaw, patternRaw, StringComparison.Ordinal))
        {
            state.Url = url;
            state.PatternRaw = patternRaw;
            state.Regex = CompileWebParserRegex(patternRaw);
            state.Matches = null;
            state.LastAttempt = DateTime.MinValue;
        }

        var rate = measure.HasOption("UpdateRate") ? measure.GetIntOption("UpdateRate", 600) : 600;
        if (rate <= 0)
        {
            rate = 600;
        }

        state.UpdateRate = TimeSpan.FromSeconds(rate);

        if (state.Matches != null && state.Matches.Count > 0)
        {
            nativeString = state.Matches[0];
            if (double.TryParse(nativeString, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                value = number;
            }
        }

        var now = DateTime.UtcNow;
        var due = state.LastAttempt == DateTime.MinValue || now - state.LastAttempt >= state.UpdateRate;
        if (!state.InFlight && due)
        {
            StartWebParserFetch(key, state);
        }
    }

    internal void WebParserCommand(SkinMeasure measure, string args)
    {
        if (!args.TrimStart().StartsWith("Update", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var target = measure;
        var rawUrl = measure.GetRaw("Url");
        var url = SkinDocument.StripQuotes(ExpandVariablesOnly(rawUrl)).Trim();
        if (url.Length > 1 && url[0] == '[' && url[^1] == ']')
        {
            var parentName = url[1..^1].Trim();
            if (_measures.TryGetValue(parentName, out var parent))
            {
                target = parent;
            }
        }

        if (_webParsers.TryGetValue(target.Name, out var state))
        {
            state.LastAttempt = DateTime.MinValue;
        }

        target.RecalculateFromCachedData();
        ScheduleMeasureRefresh();
    }

    private void StartWebParserFetch(string key, WebParserState state)
    {
        state.InFlight = true;
        state.LastAttempt = DateTime.UtcNow;
        var url = state.Url;
        var regex = state.Regex;

        _ = Task.Run(async () =>
        {
            List<string> matches;
            try
            {
                var body = await WebClient.GetStringAsync(url).ConfigureAwait(false);
                var list = new List<string>();
                if (regex != null)
                {
                    var match = regex.Match(body);
                    if (match.Success)
                    {
                        list.Add(match.Value);
                        for (var i = 1; i < match.Groups.Count; i++)
                        {
                            list.Add(match.Groups[i].Value);
                        }
                    }
                }
                else
                {
                    list.Add(body);
                }

                matches = list;
            }
            catch
            {
                matches = new List<string>();
            }

            PostToUi(() =>
            {
                if (_disposed)
                {
                    return;
                }

                if (_webParsers.TryGetValue(key, out var live))
                {
                    live.InFlight = false;
                    live.Matches = matches;
                }

                foreach (var measure in _measureList)
                {
                    if (measure.IsPlugin && measure.Plugin.Contains("webparser"))
                    {
                        measure.RecalculateFromCachedData();
                    }
                }

                RefreshLayout();
                RaiseStateChanged();
            });
        });
    }

    private static Regex? CompileWebParserRegex(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        var options = RegexOptions.None;
        var ungreedy = false;
        var flagMatch = WebRegexFlagsPattern.Match(pattern);
        if (flagMatch.Success)
        {
            pattern = pattern[flagMatch.Length..];
            foreach (var flag in flagMatch.Groups[1].Value)
            {
                switch (flag)
                {
                    case 'i':
                        options |= RegexOptions.IgnoreCase;
                        break;
                    case 's':
                        options |= RegexOptions.Singleline;
                        break;
                    case 'm':
                        options |= RegexOptions.Multiline;
                        break;
                    case 'x':
                        options |= RegexOptions.IgnorePatternWhitespace;
                        break;
                    case 'U':
                        ungreedy = true;
                        break;
                }
            }
        }

        if (ungreedy)
        {
            pattern = UngreedyStarPattern.Replace(pattern, ".*?");
            pattern = UngreedyPlusPattern.Replace(pattern, ".+?");
        }

        try
        {
            return new Regex(pattern, options, TimeSpan.FromSeconds(3));
        }
        catch
        {
            return null;
        }
    }

    internal void InputTextCommand(SkinMeasure measure, string args)
    {
        var trimmed = args.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        if (!trimmed.StartsWith("ExecuteBatch", StringComparison.OrdinalIgnoreCase))
        {
            // "Execute" is also accepted by InputText.
            if (!trimmed.StartsWith("Execute", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        if (_disposed)
        {
            return;
        }

        InputRequested?.Invoke(measure, trimmed);
    }

    // ---- Action / bang interpreter ----

    public void ExecuteAction(
        string? rawAction,
        MouseEventInfo? mouse = null,
        SkinMeter? eventMeter = null,
        SkinMeasure? sourceMeasure = null,
        string? userInput = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(rawAction))
        {
            return;
        }

        if (_actionDepth > 16)
        {
            return;
        }

        var action = Expand(rawAction);
        if (userInput != null && action.IndexOf("$UserInput$", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            action = Regex.Replace(
                action,
                @"\$UserInput\$",
                _ => userInput,
                RegexOptions.IgnoreCase);
        }

        if (mouse != null)
        {
            action = ReplaceMouseVariables(action, mouse);
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            return;
        }

        var steps = ParseActionSteps(action);
        if (steps.Count == 0)
        {
            return;
        }

        _actionDepth++;
        if (_actionDepth == 1)
        {
            _batchDirty = false;
        }

        try
        {
            ExecuteSteps(steps, 0, mouse, eventMeter, sourceMeasure);
        }
        finally
        {
            _actionDepth--;
            if (_actionDepth == 0)
            {
                FlushBatch();
            }
        }
    }

    private static string ReplaceMouseVariables(string action, MouseEventInfo mouse)
    {
        return MouseDollarPattern.Replace(action, match =>
        {
            var axis = match.Groups[1].Value;
            var isPercent = match.Groups[2].Value == ":%";
            var local = axis.Equals("X", StringComparison.OrdinalIgnoreCase) ? mouse.LocalX : mouse.LocalY;
            var offset = axis.Equals("X", StringComparison.OrdinalIgnoreCase) ? mouse.TargetX : mouse.TargetY;
            if (!isPercent)
            {
                return ((int)(local - offset)).ToString(CultureInfo.InvariantCulture);
            }

            var size = axis.Equals("X", StringComparison.OrdinalIgnoreCase) ? mouse.TargetWidth : mouse.TargetHeight;
            if (Math.Abs(size) < 0.0001)
            {
                size = 1;
            }

            var percent = (int)(((local - offset + 1) / size) * 100.0);
            return percent.ToString(CultureInfo.InvariantCulture);
        });
    }

    private sealed class ActionStep
    {
        public List<string>? Tokens { get; init; }

        public bool IsShell { get; init; }

        public bool IsDelay { get; init; }

        public int DelayMilliseconds { get; init; }
    }

    private List<ActionStep> ParseActionSteps(string text)
    {
        var steps = new List<ActionStep>();
        var index = 0;
        var length = text.Length;

        while (index < length)
        {
            while (index < length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index >= length)
            {
                break;
            }

            if (text[index] == '[')
            {
                var end = FindMatchingBracket(text, index);
                if (end < 0)
                {
                    index++;
                    continue;
                }

                var inner = text[(index + 1)..end].Trim();
                index = end + 1;
                AddBracketAction(inner, steps);
                continue;
            }

            // Traffic that is not bracketed runs until the next '[' outside quotes.
            var next = FindNextBracketOutsideQuotes(text, index);
            var segment = text[index..next].Trim();
            index = next;
            if (segment.Length == 0)
            {
                continue;
            }

            if (segment[0] == '!')
            {
                if (IsExecuteOnly(segment))
                {
                    continue;
                }

                var tokens = Tokenize(segment);
                if (tokens.Count > 0)
                {
                    AddBangStep(tokens, steps);
                }
            }
            else if (segment[0] == '"' || segment.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                     segment.Contains('\\') || segment.Contains('/'))
            {
                var tokens = Tokenize(segment);
                if (tokens.Count > 0)
                {
                    steps.Add(new ActionStep { Tokens = tokens, IsShell = true });
                }
            }
        }

        return steps;
    }

    private void AddBracketAction(string inner, List<ActionStep> steps)
    {
        if (inner.Length == 0)
        {
            return;
        }

        if (inner[0] == '!')
        {
            if (IsExecuteOnlyPrefix(inner, out var remainder))
            {
                if (remainder.Length > 0)
                {
                    var nested = ParseActionSteps(remainder);
                    steps.AddRange(nested);
                }

                return;
            }

            var tokens = Tokenize(inner);
            if (tokens.Count > 0)
            {
                AddBangStep(tokens, steps);
            }

            return;
        }

        // Bracketed shell action: ["https://..."], ["C:\file.inc"], ["exe" "arg" ...]
        var shellTokens = Tokenize(inner);
        if (shellTokens.Count > 0)
        {
            steps.Add(new ActionStep { Tokens = shellTokens, IsShell = true });
        }
    }

    private static bool IsExecuteOnly(string segment)
    {
        return IsExecuteOnlyPrefix(segment.Trim(), out var remainder) && remainder.Length == 0;
    }

    private static bool IsExecuteOnlyPrefix(string segment, out string remainder)
    {
        remainder = string.Empty;
        if (!segment.StartsWith('!'))
        {
            return false;
        }

        var i = 1;
        while (i < segment.Length && !char.IsWhiteSpace(segment[i]))
        {
            i++;
        }

        var command = segment[1..i];
        if (command.StartsWith("Rainmeter", StringComparison.OrdinalIgnoreCase))
        {
            command = command["Rainmeter".Length..];
        }

        if (!command.Equals("Execute", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        remainder = segment[i..].Trim();
        return true;
    }

    private void AddBangStep(List<string> tokens, List<ActionStep> steps)
    {
        var command = tokens[0];
        var normalized = NormalizeCommand(command);
        if (normalized == "delay")
        {
            var ms = tokens.Count > 1 ? (int)Math.Round(SkinValues.ParseDouble(tokens[1], null, 0)) : 0;
            steps.Add(new ActionStep { IsDelay = true, DelayMilliseconds = Math.Max(0, ms) });
            return;
        }

        if (normalized == "execute")
        {
            if (tokens.Count > 1)
            {
                // Reconstruct and parse any nested bracketed actions in the arguments.
                var nestedText = string.Join(" ", tokens.Skip(1));
                var nested = ParseActionSteps(nestedText);
                steps.AddRange(nested);
            }

            return;
        }

        steps.Add(new ActionStep { Tokens = tokens });
    }

    private static string NormalizeCommand(string token)
    {
        var command = token.Trim();
        if (command.StartsWith('!'))
        {
            command = command[1..];
        }

        if (command.StartsWith("Rainmeter", StringComparison.OrdinalIgnoreCase) && command.Length > "Rainmeter".Length)
        {
            command = command["Rainmeter".Length..];
        }

        return command.ToLowerInvariant();
    }

    private void ExecuteSteps(List<ActionStep> steps, int startIndex, MouseEventInfo? mouse, SkinMeter? eventMeter, SkinMeasure? sourceMeasure)
    {
        for (var i = startIndex; i < steps.Count; i++)
        {
            if (_disposed)
            {
                return;
            }

            var step = steps[i];
            if (step.IsDelay)
            {
                if (step.DelayMilliseconds <= 0)
                {
                    continue;
                }

                if (i + 1 < steps.Count)
                {
                    var remaining = steps;
                    var nextIndex = i + 1;
                    _ = Task.Delay(step.DelayMilliseconds).ContinueWith(_ =>
                    {
                        PostToUi(() =>
                        {
                            if (_disposed)
                            {
                                return;
                            }

                            _actionDepth++;
                            if (_actionDepth == 1)
                            {
                                _batchDirty = false;
                            }

                            try
                            {
                                ExecuteSteps(remaining, nextIndex, mouse, eventMeter, sourceMeasure);
                            }
                            finally
                            {
                                _actionDepth--;
                                if (_actionDepth == 0)
                                {
                                    FlushBatch();
                                }
                            }
                        });
                    });
                }

                return;
            }

            if (step.IsShell)
            {
                if (step.Tokens != null)
                {
                    ExecuteShell(step.Tokens);
                }

                continue;
            }

            if (step.Tokens != null)
            {
                ExecuteBang(step.Tokens, mouse, eventMeter, sourceMeasure);
            }
        }
    }

    private void ExecuteBang(List<string> tokens, MouseEventInfo? mouse, SkinMeter? eventMeter, SkinMeasure? sourceMeasure)
    {
        if (tokens.Count == 0)
        {
            return;
        }

        var command = NormalizeCommand(tokens[0]);
        var args = tokens.Skip(1).ToList();

        switch (command)
        {
            case "show":
                _host.ShowSkin(false);
                break;
            case "showfade":
            case "fadein":
                _host.ShowSkin(true);
                break;
            case "hide":
                _host.HideSkin(false);
                break;
            case "hidefade":
            case "fadeout":
                _host.HideSkin(true);
                break;
            case "toggle":
                _host.ToggleSkin(false);
                break;
            case "togglefade":
                _host.ToggleSkin(true);
                break;
            case "showmeter":
            case "hidemeter":
            case "togglemeter":
                if (args.Count > 0)
                {
                    SetMetersHidden(args[0], command, null);
                }

                break;
            case "refresh":
            case "refreshapp":
                if (command == "refreshapp" || (args.Count > 0 && args[0] == "*"))
                {
                    _host.RefreshAllSkins();
                }
                else
                {
                    _host.RefreshSkin();
                }

                break;
            case "update":
                if (args.Count > 0 && args[0] != "*")
                {
                    if (_measures.TryGetValue(args[0], out var updMeasure))
                    {
                        updMeasure.Update();
                    }
                }
                else
                {
                    foreach (var measure in _measureList)
                    {
                        measure.Update();
                    }
                }

                MarkVisualDirty();
                break;
            case "updatemeasure":
                if (args.Count > 0 && _measures.TryGetValue(args[0], out var updateMeasure))
                {
                    updateMeasure.Update();
                    MarkVisualDirty();
                }

                break;
            case "updatemeter":
                MarkVisualDirty();
                break;
            case "redraw":
                MarkVisualDirty();
                break;
            case "setvariable":
                if (args.Count >= 1)
                {
                    var name = args[0];
                    var value = args.Count >= 2 ? string.Join(" ", args.Skip(1)) : string.Empty;
                    SetVariable(name, value);
                }

                break;
            case "setoption":
                if (args.Count >= 2)
                {
                    var section = args[0];
                    var option = args[1];
                    var value = args.Count > 2 ? string.Join(" ", args.Skip(2)) : string.Empty;
                    SetOption(section, option, value);
                }

                break;
            case "setoptiongroup":
                if (args.Count >= 2)
                {
                    var group = args[0];
                    var option = args[1];
                    var value = args.Count > 2 ? string.Join(" ", args.Skip(2)) : string.Empty;
                    SetOptionGroup(group, option, value);
                }

                break;
            case "move":
                if (args.Count >= 2)
                {
                    var x = EvaluateNumber(args[0], 0);
                    var y = EvaluateNumber(args[1], 0);
                    _host.MoveWindow(x, y);
                }

                break;
            case "zpos":
                if (args.Count > 0)
                {
                    _host.SetZPosition(ParseZPositionArg(args[0]));
                }

                break;
            case "alwaysontop":
                _host.SetZPosition(ParseBangBool(args, false) ? 2 : 0);
                break;
            case "clickthrough":
                _host.SetClickThrough(ParseBangBool(args, false));
                break;
            case "draggable":
                _host.SetDraggable(ParseBangBool(args, true));
                break;
            case "snapedges":
                _host.SetSnapEdges(ParseBangBool(args, true));
                break;
            case "keeponscreen":
                _host.SetKeepOnScreen(ParseBangBool(args, true));
                break;
            case "saveposition":
                _host.SetSavePosition(ParseBangBool(args, true));
                break;
            case "fadeduration":
                if (args.Count > 0)
                {
                    _host.SetFadeDuration(Math.Max(0, (int)Math.Round(EvaluateNumber(args[0], 250))));
                }

                break;
            case "alpha":
                if (args.Count > 0)
                {
                    _host.SetAlphaValue((int)Math.Clamp(Math.Round(EvaluateNumber(args[0], 255)), 0, 255));
                }

                break;
            case "activateconfig":
                if (args.Count > 0)
                {
                    _host.ActivateConfig(args[0], args.Count > 1 ? args[1] : string.Empty);
                }

                break;
            case "deactivateconfig":
                if (args.Count > 0)
                {
                    _host.DeactivateConfig(args[0], args.Count > 1 ? args[1] : string.Empty);
                }

                break;
            case "toggleconfig":
                if (args.Count > 0)
                {
                    _host.ToggleConfig(args[0], args.Count > 1 ? args[1] : string.Empty);
                }

                break;
            case "commandmeasure":
                ExecuteCommandMeasure(args);
                break;
            case "pluginbang":
                ExecutePluginBang(args);
                break;
            case "writekeyvalue":
                ExecuteWriteKeyValue(args);
                break;
            case "setclip":
                if (args.Count > 0)
                {
                    _host.WriteClipboard(string.Join(" ", args));
                }

                break;
            case "execute":
                if (args.Count > 0)
                {
                    ExecuteAction(string.Join(" ", args), mouse, eventMeter, sourceMeasure);
                }

                break;
            case "focus":
            case "activate":
                _host.FocusSkin();
                break;
            default:
                // Unsupported bangs are ignored so unknown third-party skins keep running.
                break;
        }
    }

    private static int FindMatchingBracket(string text, int openIndex)
    {
        var depth = 0;
        var inQuotes = false;
        for (var i = openIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (inQuotes)
            {
                continue;
            }

            if (ch == '[')
            {
                depth++;
            }
            else if (ch == ']')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int FindNextBracketOutsideQuotes(string text, int startIndex)
    {
        var inQuotes = false;
        for (var i = startIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes && ch == '[')
            {
                return i;
            }
        }

        return text.Length;
    }

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var i = 0;
        var length = input.Length;
        while (i < length)
        {
            while (i < length && char.IsWhiteSpace(input[i]))
            {
                i++;
            }

            if (i >= length)
            {
                break;
            }

            if (input[i] == '"')
            {
                i++;
                var builder = new StringBuilder();
                while (i < length)
                {
                    if (input[i] == '"')
                    {
                        i++;
                        break;
                    }

                    builder.Append(input[i++]);
                }

                tokens.Add(builder.ToString());
            }
            else
            {
                var builder = new StringBuilder();
                while (i < length && !char.IsWhiteSpace(input[i]))
                {
                    if (input[i] == '"')
                    {
                        i++;
                        while (i < length && input[i] != '"')
                        {
                            builder.Append(input[i++]);
                        }

                        if (i < length)
                        {
                            i++;
                        }
                    }
                    else
                    {
                        builder.Append(input[i++]);
                    }
                }

                tokens.Add(builder.ToString());
            }
        }

        return tokens;
    }

    private void ExecuteShell(List<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return;
        }

        try
        {
            var fileName = tokens[0].Trim();
            if (fileName.Length == 0)
            {
                return;
            }

            if (!Path.IsPathRooted(fileName) &&
                !fileName.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !fileName.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !fileName.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) &&
                !fileName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                (fileName.Contains('\\') || fileName.Contains('/')))
            {
                var candidate = ResolveSkinPath(fileName);
                if (candidate.Length > 0 && File.Exists(candidate))
                {
                    fileName = candidate;
                }
            }

            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = true
            };

            if (tokens.Count > 1)
            {
                startInfo.Arguments = string.Join(" ", tokens.Skip(1).Select(QuoteArgument));
            }

            System.Diagnostics.Process.Start(startInfo);
        }
        catch
        {
            // Shell actions are best-effort (missing add-ons, invalid URLs...).
        }
    }

    private static string QuoteArgument(string argument)
    {
        if (argument.Length > 0 && !argument.Any(char.IsWhiteSpace) && !argument.Contains('"'))
        {
            return argument;
        }

        return "\"" + argument.Replace("\"", "\\\"") + "\"";
    }

    private static int ParseZPositionArg(string value)
    {
        var text = SkinDocument.StripQuotes(value).Trim().ToLowerInvariant();
        return text switch
        {
            "ondesktop" => -2,
            "onbottom" => -1,
            "normal" => 0,
            "ontop" => 1,
            "ontopmost" or "topmost" => 2,
            _ => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0
        };
    }

    private static bool ParseBangBool(List<string> args, bool fallback)
    {
        return args.Count == 0 ? fallback : ParseBoolText(args[0], fallback);
    }

    private static bool ParseBoolText(string? text, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var cleaned = SkinDocument.StripQuotes(text.Trim());
        if (cleaned.Length == 0)
        {
            return fallback;
        }

        return cleaned.ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => SkinValues.ParseDouble(cleaned, null, fallback ? 1 : 0) > 0.0001
        };
    }

    private void SetVariable(string name, string value)
    {
        var cleaned = SkinDocument.StripQuotes(value.Trim());
        string stored;
        if (cleaned.Length == 0)
        {
            stored = string.Empty;
        }
        else if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain))
        {
            stored = FormatTrimmed(plain);
        }
        else if (SkinExpression.TryEvaluate(cleaned, ResolveFormulaIdentifier, out var evaluated))
        {
            stored = FormatTrimmed(evaluated);
        }
        else
        {
            stored = cleaned;
        }

        _variableOverrides[name] = stored;
        MarkVisualDirty();
    }

    private static string FormatTrimmed(double value)
    {
        if (Math.Abs(value) < 0.0000000001)
        {
            value = 0;
        }

        var text = value.ToString("0.#####", CultureInfo.InvariantCulture);
        return text.Length == 0 ? "0" : text;
    }

    private void SetOption(string section, string option, string value)
    {
        if (section.Equals("Rainmeter", StringComparison.OrdinalIgnoreCase))
        {
            SetSkinOption(option, value);
            return;
        }

        if (_meters.TryGetValue(section, out var meter))
        {
            meter.SetOption(option, value);
            MarkVisualDirty();
            return;
        }

        if (_measures.TryGetValue(section, out var measure))
        {
            measure.SetRawOption(option, value);
            measure.RefreshOptionCache();
            MarkVisualDirty();
        }
    }

    private void SetSkinOption(string option, string value)
    {
        var cleaned = SkinDocument.StripQuotes(value.Trim());
        switch (option.Trim().ToLowerInvariant())
        {
            case "update":
                if (cleaned.Length == 0)
                {
                    _host.SetUpdateInterval(1000);
                }
                else
                {
                    var interval = (int)Math.Round(EvaluateNumber(cleaned, 1000));
                    _host.SetUpdateInterval(interval < 0 ? -1 : Math.Max(16, interval));
                }

                break;
            case "alpha":
            case "alphavalue":
                _host.SetAlphaValue((int)Math.Clamp(Math.Round(EvaluateNumber(cleaned, 255)), 0, 255));
                break;
            case "fadeduration":
                _host.SetFadeDuration(Math.Max(0, (int)Math.Round(EvaluateNumber(cleaned, 250))));
                break;
            case "clickthrough":
                _host.SetClickThrough(ParseBoolText(cleaned, false));
                break;
            case "draggable":
                _host.SetDraggable(ParseBoolText(cleaned, true));
                break;
            case "snapedges":
                _host.SetSnapEdges(ParseBoolText(cleaned, true));
                break;
            case "keeponscreen":
                _host.SetKeepOnScreen(ParseBoolText(cleaned, true));
                break;
            case "saveposition":
                _host.SetSavePosition(ParseBoolText(cleaned, true));
                break;
            case "alwaysontop":
                _host.SetZPosition(ParseBoolText(cleaned, false) ? 2 : 0);
                break;
        }
    }

    private void SetOptionGroup(string group, string option, string value)
    {
        if (string.IsNullOrWhiteSpace(group))
        {
            return;
        }

        var changed = false;
        foreach (var meter in _meterList)
        {
            if (group == "*" || meter.Group.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Any(part => part.Equals(group, StringComparison.OrdinalIgnoreCase)))
            {
                meter.SetOption(option, value);
                changed = true;
            }
        }

        foreach (var measure in _measureList)
        {
            if (group == "*" || measure.BelongsToGroup(group))
            {
                measure.SetRawOption(option, value);
                measure.RefreshOptionCache();
                changed = true;
            }
        }

        if (changed)
        {
            MarkVisualDirty();
        }
    }

    private void SetMetersHidden(string target, string command, bool? explicitHidden)
    {
        var changed = false;
        foreach (var meter in _meterList)
        {
            var match = target == "*" ||
                        meter.Section.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                        meter.Group.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .Any(part => part.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (!match)
            {
                continue;
            }

            bool hide;
            if (explicitHidden.HasValue)
            {
                hide = explicitHidden.Value;
            }
            else if (command == "hidemeter")
            {
                hide = true;
            }
            else if (command == "showmeter")
            {
                hide = false;
            }
            else
            {
                hide = !meter.GetBoolOption("Hidden");
            }

            meter.SetOption("Hidden", hide ? "1" : "0");
            changed = true;
        }

        if (changed)
        {
            MarkVisualDirty();
        }
    }

    private void ExecuteCommandMeasure(List<string> args)
    {
        if (args.Count == 0)
        {
            return;
        }

        string measureName;
        string measureArgs;
        if (args.Count == 1)
        {
            var single = args[0].Trim();
            var space = single.IndexOfAny(new[] { ' ', '\t' });
            if (space > 0)
            {
                measureName = single[..space];
                measureArgs = single[(space + 1)..].Trim();
            }
            else
            {
                measureName = single;
                measureArgs = string.Empty;
            }
        }
        else
        {
            measureName = args[0];
            measureArgs = string.Join(" ", args.Skip(1));
        }

        if (_measures.TryGetValue(measureName, out var measure))
        {
            executePlugin(measure, measureArgs);
        }
    }

    private void ExecutePluginBang(List<string> args)
    {
        if (args.Count == 0)
        {
            return;
        }

        var combined = args.Count == 1 ? args[0] : string.Join(" ", args);
        combined = combined.Trim();
        if (combined.Length == 0)
        {
            return;
        }

        var space = combined.IndexOfAny(new[] { ' ', '\t' });
        var measureName = space > 0 ? combined[..space] : combined;
        var measureArgs = space > 0 ? combined[(space + 1)..].Trim() : string.Empty;
        if (_measures.TryGetValue(measureName, out var measure))
        {
            executePlugin(measure, measureArgs);
        }
    }

    private static void executePlugin(SkinMeasure measure, string args)
    {
        try
        {
            measure.ExecutePluginCommand(args);
        }
        catch
        {
            // Plugin command failures should not break the skin.
        }
    }

    private void ExecuteWriteKeyValue(List<string> args)
    {
        if (args.Count < 3)
        {
            return;
        }

        string section;
        string key;
        string value;
        string file;
        if (args.Count == 3)
        {
            section = args[0];
            key = args[1];
            value = args[2];
            file = Document.SkinPath;
        }
        else if (args.Count == 4)
        {
            section = args[0];
            key = args[1];
            value = args[2];
            file = args[3];
        }
        else
        {
            section = args[0];
            key = args[1];
            file = args[^1];
            value = string.Join(" ", args.Skip(2).Take(args.Count - 3));
        }

        var rawFile = file.Trim().Trim('"');
        if (rawFile.Length == 0)
        {
            return;
        }

        if (rawFile.Contains("..\\", StringComparison.Ordinal) || rawFile.Contains("../", StringComparison.Ordinal) ||
            rawFile.Contains(".." + Path.DirectorySeparatorChar) || rawFile.Contains(".." + Path.AltDirectorySeparatorChar))
        {
            return;
        }

        string fullPath;
        try
        {
            var normalized = rawFile.Replace('/', Path.DirectorySeparatorChar);
            fullPath = Path.IsPathRooted(normalized)
                ? Path.GetFullPath(normalized)
                : Path.GetFullPath(Path.Combine(Document.SkinDirectory, normalized));
        }
        catch
        {
            return;
        }

        if (!File.Exists(fullPath))
        {
            return;
        }

        var allowed = false;
        foreach (var root in new[] { Document.SkinRootDirectory, Document.SettingsDirectory })
        {
            try
            {
                var rootFull = Path.GetFullPath(root)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fullPath, Document.SkinPath, StringComparison.OrdinalIgnoreCase))
                {
                    allowed = true;
                    break;
                }
            }
            catch
            {
                // Ignore malformed roots.
            }
        }

        if (!allowed)
        {
            return;
        }

        try
        {
            if ((File.GetAttributes(fullPath) & FileAttributes.ReadOnly) != 0)
            {
                return;
            }
        }
        catch
        {
            return;
        }

        try
        {
            WriteIniValue(fullPath, section, key, value);
        }
        catch
        {
            // A failed write must not crash the skin.
        }
    }

    private static void WriteIniValue(string path, string sectionName, string key, string value)
    {
        var bytes = File.ReadAllBytes(path);
        Encoding encoding = new UTF8Encoding(false);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = new UTF8Encoding(true);

        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = Encoding.Unicode;

        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = Encoding.BigEndianUnicode;

        }

        var text = SkinTextReader.Decode(bytes);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (!text.Contains('\n') && text.Contains('\r'))
        {
            newline = "\r";
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        var inTargetSection = false;
        var sectionFound = false;
        var keyFound = false;
        var insertIndex = -1;

        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length > 1 && trimmed[0] == '[' && trimmed[^1] == ']')
            {
                var name = trimmed[1..^1].Trim();
                inTargetSection = name.Equals(sectionName, StringComparison.OrdinalIgnoreCase);
                if (inTargetSection)
                {
                    sectionFound = true;
                    insertIndex = i + 1;
                }

                continue;
            }

            if (!inTargetSection)
            {
                continue;
            }

            if (trimmed.Length > 0 && !trimmed.StartsWith(';') && !trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                insertIndex = i + 1;
            }

            var equals = lines[i].IndexOf('=');
            if (equals > 0 && lines[i][..equals].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = lines[i][..equals].TrimEnd() + "=" + value;
                keyFound = true;
                break;
            }
        }

        if (!keyFound)
        {
            if (sectionFound && insertIndex >= 0 && insertIndex <= lines.Count)
            {
                lines.Insert(insertIndex, key + "=" + value);
            }
            else
            {
                if (lines.Count > 0 && lines[^1].Length != 0)
                {
                    lines.Add(string.Empty);
                }

                lines.Add("[" + sectionName + "]");
                lines.Add(key + "=" + value);
            }
        }

        var output = string.Join(newline, lines);
        File.WriteAllText(path, output, encoding);
    }

    private void MarkVisualDirty()
    {
        _batchDirty = true;
    }

    private void FlushBatch()
    {
        if (!_batchDirty || _disposed)
        {
            return;
        }

        _batchDirty = false;
        RefreshLayout();
        RaiseStateChanged();
    }

    internal void RaiseStateChanged()
    {
        if (!_disposed)
        {
            StateChanged?.Invoke();
        }
    }

    private void PostToUi(Action action)
    {
        try
        {
            if (_syncContext != null)
            {
                _syncContext.Post(_ => action(), null);
                return;
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null)
            {
                dispatcher.BeginInvoke(action);
                return;
            }
        }
        catch
        {
            // Fall through to inline execution.
        }

        action();
    }

    public void Unload()
    {
        if (_closeActionExecuted || _disposed)
        {
            return;
        }

        _closeActionExecuted = true;
        if (!string.IsNullOrWhiteSpace(Options.OnCloseAction))
        {
            ExecuteAction(Options.OnCloseAction, null, null, null);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StateChanged = null;
        ImmediateUpdateRequested = null;
        InputRequested = null;
    }

    private sealed class WebParserState
    {
        public string Url { get; set; } = string.Empty;

        public string PatternRaw { get; set; } = string.Empty;

        public Regex? Regex { get; set; }

        public TimeSpan UpdateRate { get; set; } = TimeSpan.FromSeconds(600);

        public DateTime LastAttempt { get; set; } = DateTime.MinValue;

        public bool InFlight { get; set; }

        public List<string>? Matches { get; set; }
    }

    private sealed class LayoutOnlySkinHost : ISkinHost
    {
        public static readonly LayoutOnlySkinHost Instance = new();

        public double WindowWidth => 0;

        public double WindowHeight => 0;

        public void ShowSkin(bool fade) { }

        public void HideSkin(bool fade) { }

        public void ToggleSkin(bool fade) { }

        public void RefreshSkin() { }

        public void RefreshAllSkins() { }

        public void UnloadSkin() { }

        public void NotifySkinSizeChanged() { }

        public void MoveWindow(double x, double y) { }

        public void SetZPosition(int zPosition) { }

        public void SetClickThrough(bool value) { }

        public bool GetClickThrough() => false;

        public void SetDraggable(bool value) { }

        public bool GetDraggable() => true;

        public void SetSnapEdges(bool value) { }

        public bool GetSnapEdges() => true;

        public void SetKeepOnScreen(bool value) { }

        public bool GetKeepOnScreen() => true;

        public void SetSavePosition(bool value) { }

        public void SetAlphaValue(int alpha) { }

        public void SetFadeDuration(int milliseconds) { }

        public void SetUpdateInterval(int milliseconds) { }

        public void ActivateConfig(string config, string file) { }

        public void DeactivateConfig(string config, string file) { }

        public void ToggleConfig(string config, string file) { }

        public void OpenWidgetsManager() { }

        public void WriteClipboard(string text) { }

        public void FocusSkin() { }
    }
}
