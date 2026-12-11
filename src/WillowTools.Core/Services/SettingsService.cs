using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class SettingsService : ISettingsService
{
    private readonly string _settingsPath;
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
        
        _settingsPath = Path.Combine(appDataPath, "settings.json");
        var rulesPath = Path.Combine(appDataPath, "application-rules.json");
        
        LoadSettings();
        LoadApplicationRules();
    }

    public Task<SettingsModel> GetSettingsAsync()
    {
        return Task.FromResult(_settings);
    }

    public Task<OperationResult> UpdateSettingsAsync(SettingsModel settings)
    {
        _settings = settings with { };
        SaveSettings();
        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs("All"));
        return Task.FromResult(OperationResult.Ok("Settings updated"));
    }

    public Task<OperationResult> ResetSettingsAsync()
    {
        _settings = new SettingsModel();
        SaveSettings();
        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs("All"));
        return Task.FromResult(OperationResult.Ok("Settings reset to defaults"));
    }

    public Task<ApplicationRulesModel> GetApplicationRulesAsync()
    {
        return Task.FromResult(_applicationRules);
    }

    public Task<OperationResult> UpdateApplicationRulesAsync(ApplicationRulesModel rules)
    {
        _applicationRules = rules with { };
        SaveApplicationRules();
        return Task.FromResult(OperationResult.Ok("Application rules updated"));
    }

    public Task<string> ExportSettingsAsync()
    {
        var export = new
        {
            Settings = _settings,
            ApplicationRules = _applicationRules,
            ExportedAt = DateTimeOffset.UtcNow
        };
        return Task.FromResult(JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true }));
    }

    public Task<OperationResult> ImportSettingsAsync(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            
            if (root.TryGetProperty("Settings", out var settingsElement))
            {
                _settings = JsonSerializer.Deserialize<SettingsModel>(settingsElement.GetRawText()) ?? new SettingsModel();
                SaveSettings();
            }
            
            if (root.TryGetProperty("ApplicationRules", out var rulesElement))
            {
                _applicationRules = JsonSerializer.Deserialize<ApplicationRulesModel>(rulesElement.GetRawText()) ?? new ApplicationRulesModel();
                SaveApplicationRules();
            }
            
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs("All"));
            return Task.FromResult(OperationResult.Ok("Settings imported"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperationResult.Fail($"Failed to import settings: {ex.Message}"));
        }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                _settings = JsonSerializer.Deserialize<SettingsModel>(json) ?? new SettingsModel();
            }
            else
            {
                _settings = new SettingsModel();
            }
        }
        catch
        {
            _settings = new SettingsModel();
        }
    }

    private void SaveSettings()
    {
        try
        {
            var json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception)
        {
            // Log error
        }
    }

    private void LoadApplicationRules()
    {
        var rulesPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools", "application-rules.json");
        
        try
        {
            if (File.Exists(rulesPath))
            {
                var json = File.ReadAllText(rulesPath);
                _applicationRules = JsonSerializer.Deserialize<ApplicationRulesModel>(json) ?? new ApplicationRulesModel();
            }
            else
            {
                _applicationRules = new ApplicationRulesModel();
            }
        }
        catch
        {
            _applicationRules = new ApplicationRulesModel();
        }
    }

    private void SaveApplicationRules()
    {
        try
        {
            var rulesPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WillowTools", "application-rules.json");
            
            var json = JsonSerializer.Serialize(_applicationRules, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(rulesPath, json);
        }
        catch (Exception)
        {
            // Log error
        }
    }
}