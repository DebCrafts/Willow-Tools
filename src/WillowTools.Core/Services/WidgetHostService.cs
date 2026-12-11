using System.Collections.Concurrent;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class WidgetHostService : IWidgetHostService
{
    private readonly ConcurrentDictionary<string, WidgetInfo> _widgets = new();
    private readonly ISettingsService _settingsService;

    public event EventHandler<WidgetUpdateEventArgs>? WidgetUpdated;

    public WidgetHostService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        InitializeBuiltInWidgets();
    }

    private void InitializeBuiltInWidgets()
    {
        var builtInWidgets = new[]
        {
            ("clock", "Clock", "native", "Displays current time"),
            ("system-monitor", "System Monitor", "native", "CPU, RAM, Disk, Network"),
            ("weather", "Weather", "native", "Current weather conditions"),
            ("audio-visualizer", "Audio Visualizer", "native", "Real-time audio spectrum"),
        };

        foreach (var (id, name, type, description) in builtInWidgets)
        {
            _widgets.TryAdd(id, new WidgetInfo
            {
                Id = id,
                Name = name,
                Type = type,
                Path = $"builtin:{id}",
                Config = new Dictionary<string, string> { ["description"] = description }
            });
        }
    }

    public Task<IReadOnlyList<WidgetInfo>> GetWidgetsAsync()
    {
        return Task.FromResult<IReadOnlyList<WidgetInfo>>(_widgets.Values.ToList().AsReadOnly());
    }

    public Task<OperationResult> LoadWidgetAsync(string widgetId, int monitorIndex, double x, double y, double width, double height, IReadOnlyDictionary<string, string>? config = null)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return Task.FromResult(OperationResult.Fail($"Widget not found: {widgetId}"));
        }

        var mergedConfig = new Dictionary<string, string>(widget.Config);
        if (config != null)
        {
            foreach (var kvp in config)
                mergedConfig[kvp.Key] = kvp.Value;
        }

        var loadedWidget = widget with
        {
            MonitorIndex = monitorIndex,
            X = x,
            Y = y,
            Width = width,
            Height = height,
            IsActive = true,
            Config = mergedConfig
        };

        _widgets[widgetId] = loadedWidget;
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.Loaded, loadedWidget));

        return Task.FromResult(OperationResult.Ok($"Widget {widgetId} loaded on monitor {monitorIndex}"));
    }

    public Task<OperationResult> UnloadWidgetAsync(string widgetId)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return Task.FromResult(OperationResult.Fail($"Widget not found: {widgetId}"));
        }

        var unloadedWidget = widget with { IsActive = false };
        _widgets[widgetId] = unloadedWidget;
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.Unloaded, unloadedWidget));

        return Task.FromResult(OperationResult.Ok($"Widget {widgetId} unloaded"));
    }

    public Task<OperationResult> UpdateWidgetConfigAsync(string widgetId, IReadOnlyDictionary<string, string> config)
    {
        if (!_widgets.TryGetValue(widgetId, out var widget))
        {
            return Task.FromResult(OperationResult.Fail($"Widget not found: {widgetId}"));
        }

        var mergedConfig = new Dictionary<string, string>(widget.Config);
        foreach (var kvp in config)
            mergedConfig[kvp.Key] = kvp.Value;

        var updatedWidget = widget with { Config = mergedConfig };
        _widgets[widgetId] = updatedWidget;
        WidgetUpdated?.Invoke(this, new WidgetUpdateEventArgs(widgetId, WidgetUpdateType.ConfigChanged, updatedWidget));

        return Task.FromResult(OperationResult.Ok($"Widget {widgetId} config updated"));
    }

    public Task<OperationResult> ImportRainmeterSkinAsync(string skinPath, string destinationFolder)
    {
        // TODO: Implement Rainmeter skin import
        return Task.FromResult(OperationResult.Fail("Rainmeter import not yet implemented"));
    }
}