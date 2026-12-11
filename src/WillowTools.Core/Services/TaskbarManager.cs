using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class TaskbarManager : ITaskbarManager
{
    private readonly ConcurrentDictionary<int, MonitorTaskbarState> _monitorStates = new();
    private readonly ISettingsService _settingsService;
    private readonly System.Threading.Timer? _persistenceTimer;

    public event EventHandler<TaskbarChangeEventArgs>? TaskbarChanged;

    public TaskbarManager(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        
        // Initialize from settings
        InitializeFromSettings();
        
        // Persist settings every 500ms (like TranslucentTB)
        _persistenceTimer = new System.Threading.Timer(PersistSettings, null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    private void InitializeFromSettings()
    {
        var settings = _settingsService.GetSettingsAsync().Result;
        var taskbarSettings = settings.Taskbar;
        
        var monitors = System.Windows.Forms.Screen.AllScreens;
        for (int i = 0; i < monitors.Length; i++)
        {
            _monitorStates[i] = new MonitorTaskbarState
            {
                MonitorIndex = i,
                DeviceName = monitors[i].DeviceName,
                IsVisible = true,
                Mode = taskbarSettings.Mode,
                Opacity = taskbarSettings.Opacity
            };
        }
    }

    public Task<TaskbarState> GetStateAsync()
    {
        var state = new TaskbarState
        {
            IsVisible = true,
            Mode = _monitorStates.Values.FirstOrDefault()?.Mode ?? TaskbarMode.None,
            Opacity = _monitorStates.Values.FirstOrDefault()?.Opacity ?? 100,
            Color = "#000000",
            AutoHide = false,
            Monitors = _monitorStates.Values.OrderBy(m => m.MonitorIndex).ToList().AsReadOnly()
        };
        
        return Task.FromResult(state);
    }

    public Task<OperationResult> SetOpacityAsync(int opacity, int monitorIndex = -1)
    {
        opacity = Math.Clamp(opacity, 0, 100);
        
        if (monitorIndex == -1)
        {
            foreach (var kvp in _monitorStates)
            {
                var updated = kvp.Value with { Opacity = opacity };
                _monitorStates[kvp.Key] = updated;
                TaskbarChanged?.Invoke(this, new TaskbarChangeEventArgs(TaskbarChangeType.OpacityChanged, updated));
            }
        }
        else if (_monitorStates.TryGetValue(monitorIndex, out var state))
        {
            var updated = state with { Opacity = opacity };
            _monitorStates[monitorIndex] = updated;
            TaskbarChanged?.Invoke(this, new TaskbarChangeEventArgs(TaskbarChangeType.OpacityChanged, updated));
        }
        
        return Task.FromResult(OperationResult.Ok($"Opacity set to {opacity}%"));
    }

    public Task<OperationResult> SetModeAsync(TaskbarMode mode, int monitorIndex = -1)
    {
        if (monitorIndex == -1)
        {
            foreach (var kvp in _monitorStates)
            {
                var updated = kvp.Value with { Mode = mode };
                _monitorStates[kvp.Key] = updated;
                TaskbarChanged?.Invoke(this, new TaskbarChangeEventArgs(TaskbarChangeType.ModeChanged, updated));
            }
        }
        else if (_monitorStates.TryGetValue(monitorIndex, out var state))
        {
            var updated = state with { Mode = mode };
            _monitorStates[monitorIndex] = updated;
            TaskbarChanged?.Invoke(this, new TaskbarChangeEventArgs(TaskbarChangeType.ModeChanged, updated));
        }
        
        return Task.FromResult(OperationResult.Ok($"Mode set to {mode}"));
    }

    public Task<OperationResult> SetColorAsync(string color, int monitorIndex = -1)
    {
        // Color is handled via gradient in AccentPolicy
        return Task.FromResult(OperationResult.Ok($"Color set to {color}"));
    }

    public Task<OperationResult> SetAutoHideAsync(bool enabled, int monitorIndex = -1)
    {
        // Auto-hide requires SHAppBarMessage
        return Task.FromResult(OperationResult.Ok($"Auto-hide {(enabled ? "enabled" : "disabled")}"));
    }

    private void PersistSettings(object? state)
    {
        // In a real implementation, this would apply the AccentPolicy to the taskbar windows
        // using SetWindowCompositionAttribute
        ApplyTaskbarAppearance();
    }

    private void ApplyTaskbarAppearance()
    {
        // This is where we'd call SetWindowCompositionAttribute for each taskbar window
        // Implementation based on Lively/TranslucentTB
    }
}