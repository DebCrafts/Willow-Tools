using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using WillowTools.Common.Services;
using WillowTools.Core.Storage;

namespace WillowTools.Core.Services;

public class SettingsService : ISettingsService, IDisposable
{
    private static readonly JsonSerializerOptions s_exportOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions s_importOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly JsonStore<SettingsModel> _settingsStore;
    private readonly JsonStore<ApplicationRulesModel> _rulesStore;
    private SettingsModel _settings = new();
    private ApplicationRulesModel _applicationRules = new();
    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private readonly SemaphoreSlim _rulesLock = new(1, 1);

    public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

    public SettingsService()
    {
        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools");
        Directory.CreateDirectory(appDataPath);
        
        _settingsStore = new JsonStore<SettingsModel>(Path.Combine(appDataPath, "settings.json"));
        _rulesStore = new JsonStore<ApplicationRulesModel>(Path.Combine(appDataPath, "application-rules.json"));
        
        _settings = _settingsStore.Load(new SettingsModel());
        _applicationRules = _rulesStore.Load(new ApplicationRulesModel());
    }

    public SettingsModel CurrentSettings => Volatile.Read(ref _settings);

    public Task<SettingsModel> GetSettingsAsync()
    {
        return Task.FromResult(CurrentSettings);
    }

    public Task<OperationResult> UpdateSettingsAsync(SettingsModel settings)
    {
        string? changedSection = null;
        
        lock (_settingsLock)
        {
            // Determine which section changed for more granular events
            if (_settings.StartMinimized != settings.StartMinimized ||
                _settings.StartWithWindows != settings.StartWithWindows ||
                _settings.CheckUpdates != settings.CheckUpdates ||
                _settings.Language != settings.Language)
            {
                changedSection = "General";
            }
            else if (_settings.Theme != settings.Theme)
            {
                changedSection = "Theme";
            }
            else if (_settings.PauseOnFullscreen != settings.PauseOnFullscreen ||
                     _settings.PauseOnBattery != settings.PauseOnBattery ||
                     _settings.MaxFps != settings.MaxFps ||
                     _settings.HardwareAcceleration != settings.HardwareAcceleration)
            {
                changedSection = "Performance";
            }
            else if (_settings.Arrangement != settings.Arrangement ||
                     _settings.SlideshowEnabled != settings.SlideshowEnabled ||
                     _settings.SlideshowIntervalSeconds != settings.SlideshowIntervalSeconds ||
                     _settings.Transition != settings.Transition)
            {
                changedSection = "Wallpaper";
            }
            else if (!_settings.Taskbar.Equals(settings.Taskbar))
            {
                changedSection = "Taskbar";
            }
            else if (!_settings.Widgets.Equals(settings.Widgets))
            {
                changedSection = "Widgets";
            }
            else
            {
                changedSection = "All";
            }

            Volatile.Write(ref _settings, settings with { });
            _settingsStore.Save(_settings);
        }
        // lock release publishes the new snapshot to CurrentSettings readers.

        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(changedSection));
        return Task.FromResult(OperationResult.Ok("Settings updated"));
    }

    public Task<OperationResult> ResetSettingsAsync()
    {
        lock (_settingsLock)
        {
            Volatile.Write(ref _settings, new SettingsModel());
            _settingsStore.Save(_settings);
        }

        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs("All"));
        return Task.FromResult(OperationResult.Ok("Settings reset to defaults"));
    }

    public Task<ApplicationRulesModel> GetApplicationRulesAsync()
    {
        return Task.FromResult(_applicationRules);
    }

    public Task<OperationResult> UpdateApplicationRulesAsync(ApplicationRulesModel rules)
    {
        lock (_rulesLock)
        {
            Volatile.Write(ref _applicationRules, rules with { });
            _rulesStore.Save(_applicationRules);
        }

        return Task.FromResult(OperationResult.Ok("Application rules updated"));
    }

    public Task<string> ExportSettingsAsync()
    {
        var export = new
        {
            Settings = CurrentSettings,
            ApplicationRules = _applicationRules,
            ExportedAt = DateTimeOffset.UtcNow
        };
        // Use cached options to avoid allocation
        return Task.FromResult(JsonSerializer.Serialize(export, s_exportOptions));
    }

    public Task<OperationResult> ImportSettingsAsync(string json)
    {
        try
        {
            // Single parse with cached options
            var export = JsonSerializer.Deserialize<SettingsExport>(json, s_importOptions);
            if (export?.Settings != null)
            {
                lock (_settingsLock)
                {
                    Volatile.Write(ref _settings, export.Settings);
                    _settingsStore.Save(_settings);
                }
                SettingsChanged?.Invoke(this, new SettingsChangedEventArgs("All"));
            }
            
            if (export?.ApplicationRules != null)
            {
                lock (_rulesLock)
                {
                    Volatile.Write(ref _applicationRules, export.ApplicationRules);
                    _rulesStore.Save(_applicationRules);
                }
            }
            
            return Task.FromResult(OperationResult.Ok("Settings imported"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"Failed to import settings: {ex.Message}"));
        }
    }

    public void Dispose()
    {
        _settingsStore.Dispose();
        _rulesStore.Dispose();
    }

    private sealed class SettingsExport
    {
        public SettingsModel? Settings { get; set; }
        public ApplicationRulesModel? ApplicationRules { get; set; }
        public DateTimeOffset ExportedAt { get; set; }
    }
}