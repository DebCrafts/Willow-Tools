using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WillowTools.Common.Services;
using WillowTools.Core.Storage;

namespace WillowTools.Core.Services;

/// <summary>
/// Captures and restores complete desktop setups (wallpapers, widgets,
/// taskbar styling and theme), and switches profiles automatically on a
/// simple weekly schedule.
/// </summary>
public sealed class ProfileService : IProfileService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ISettingsService _settingsService;
    private readonly IWallpaperEngine _wallpaperEngine;
    private readonly IWidgetHostService _widgetHostService;
    private readonly ITaskbarManager _taskbarManager;
    private readonly IDisplayManager _displayManager;
    private readonly ILogger<ProfileService> _logger;
    private readonly JsonStore<ProfileStore> _storeFile;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _lastRuns = new();
    private System.Threading.Timer? _scheduler;
    private ProfileStore _store = new();
    private bool _applying;
    private bool _disposed;

    public ProfileService(
        ISettingsService settingsService,
        IWallpaperEngine wallpaperEngine,
        IWidgetHostService widgetHostService,
        ITaskbarManager taskbarManager,
        IDisplayManager displayManager,
        ILogger<ProfileService> logger)
    {
        _settingsService = settingsService;
        _wallpaperEngine = wallpaperEngine;
        _widgetHostService = widgetHostService;
        _taskbarManager = taskbarManager;
        _displayManager = displayManager;
        _logger = logger;

        var storePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WillowTools",
            "profiles.json");

        _storeFile = new JsonStore<ProfileStore>(
            storePath,
            JsonOptions,
            ex => _logger.LogWarning(ex, "Could not read saved profiles"),
            ex => _logger.LogWarning(ex, "Could not persist profiles"));

        LoadStore();
        
        // Schedule timer only runs when there are enabled schedule entries
        UpdateSchedulerTimer();
    }

    public event EventHandler? ProfilesChanged;

    public Task<IReadOnlyList<ProfileInfo>> GetProfilesAsync()
    {
        lock (_store)
        {
            var list = _store.Profiles
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => ToInfo(p, p.Id == _store.ActiveProfileId))
                .ToList();
            return Task.FromResult<IReadOnlyList<ProfileInfo>>(list);
        }
    }

    public async Task<OperationResult> SaveProfileAsync(string name, string? description = null)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return OperationResult.Fail("Give the profile a name first.");
        }

        await _gate.WaitAsync();
        try
        {
            var settings = await _settingsService.GetSettingsAsync();
            var activeWallpapers = await _wallpaperEngine.GetActiveWallpapersAsync();
            var widgets = await _widgetHostService.GetWidgetsAsync();
            var taskbar = await _taskbarManager.GetStateAsync();
            var now = DateTimeOffset.Now;

            var stored = new StoredProfile
            {
                Name = name,
                Description = description?.Trim() ?? string.Empty,
                Theme = settings.Theme,
                UpdatedAt = now,
                Wallpapers = activeWallpapers.Values
                    .OrderBy(w => w.MonitorIndex)
                    .Select(w => new StoredWallpaper
                    {
                        Id = w.Id,
                        Name = w.Name,
                        Path = w.Path,
                        MonitorIndex = w.MonitorIndex
                    })
                    .ToList(),
                Widgets = widgets
                    .Where(w => w.IsActive)
                    .Select(w => new StoredWidget
                    {
                        Id = w.Id,
                        MonitorIndex = w.MonitorIndex,
                        X = w.X,
                        Y = w.Y,
                        Width = w.Width,
                        Height = w.Height,
                        Opacity = w.Opacity,
                        ClickThrough = w.ClickThrough,
                        Locked = w.Locked,
                        Layer = w.Layer,
                        Config = w.Config.ToDictionary(pair => pair.Key, pair => pair.Value)
                    })
                    .ToList(),
                Taskbar = new StoredTaskbar
                {
                    Mode = taskbar.Mode,
                    Opacity = taskbar.Opacity,
                    Color = taskbar.Color,
                    AutoHide = taskbar.AutoHide,
                    Visible = taskbar.IsVisible
                }
            };

            bool created;
            lock (_store)
            {
                var existing = _store.Profiles.FirstOrDefault(
                    p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

                if (existing != null)
                {
                    stored.Id = existing.Id;
                    stored.CreatedAt = existing.CreatedAt;
                    _store.Profiles.Remove(existing);
                    created = false;
                }
                else
                {
                    stored.Id = "profile-" + Guid.NewGuid().ToString("N")[..8];
                    stored.CreatedAt = now;
                    created = true;
                }

                _store.Profiles.Add(stored);
            }

            SaveStore();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            _logger.LogInformation("Saved profile {Name} ({Id})", stored.Name, stored.Id);
            return OperationResult.Ok(created
                ? $"Profile “{stored.Name}” saved."
                : $"Profile “{stored.Name}” updated.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save profile {Name}", name);
            return OperationResult.Fail($"Could not save the profile: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult> ApplyProfileAsync(string profileId)
    {
        StoredProfile? profile;
        lock (_store)
        {
            profile = _store.Profiles.FirstOrDefault(p => p.Id == profileId);
        }

        if (profile == null)
        {
            return OperationResult.Fail("Profile not found.");
        }

        await _gate.WaitAsync();
        try
        {
            var errors = new List<string>();

            // Wallpapers: clear every monitor, then restore the saved set.
            var displays = await _displayManager.GetMonitorsAsync();
            foreach (var display in displays)
            {
                await _wallpaperEngine.CloseWallpaperAsync(display.Index);
            }

            foreach (var wallpaper in profile.Wallpapers)
            {
                var result = await _wallpaperEngine.SetWallpaperAsync(wallpaper.Id, wallpaper.MonitorIndex);
                if (!result.Success)
                {
                    errors.Add(wallpaper.Name);
                }
            }

            // Widgets: deactivate what is open, then restore the profile layout.
            var widgetsNow = await _widgetHostService.GetWidgetsAsync();
            foreach (var widget in widgetsNow.Where(w => w.IsActive))
            {
                await _widgetHostService.UnloadWidgetAsync(widget.Id);
            }

            foreach (var widget in profile.Widgets)
            {
                var config = widget.Config.Count == 0
                    ? null
                    : new Dictionary<string, string>(widget.Config);
                var result = await _widgetHostService.LoadWidgetAsync(
                    widget.Id,
                    widget.MonitorIndex,
                    widget.X,
                    widget.Y,
                    widget.Width,
                    widget.Height,
                    config,
                    autoPlace: false);
                if (!result.Success)
                {
                    errors.Add(widget.Id);
                    continue;
                }

                if (widget.Locked)
                {
                    await _widgetHostService.SetWidgetLockedAsync(widget.Id, true);
                }
            }

            // Taskbar styling.
            var taskbar = profile.Taskbar;
            await _taskbarManager.SetModeAsync(taskbar.Mode);
            await _taskbarManager.SetOpacityAsync(taskbar.Opacity);
            await _taskbarManager.SetColorAsync(taskbar.Color);
            await _taskbarManager.SetAutoHideAsync(taskbar.AutoHide);
            await _taskbarManager.SetVisibleAsync(taskbar.Visible);

            // Theme follows the profile too.
            if (!string.IsNullOrWhiteSpace(profile.Theme))
            {
                var settings = await _settingsService.GetSettingsAsync();
                await _settingsService.UpdateSettingsAsync(settings with { Theme = profile.Theme });
            }

            lock (_store)
            {
                _store.ActiveProfileId = profile.Id;
                profile.UpdatedAt = DateTimeOffset.Now;
            }

            SaveStore();
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            _logger.LogInformation("Applied profile {Name} ({Id})", profile.Name, profile.Id);

            if (errors.Count > 0)
            {
                return OperationResult.Ok(
                    $"Profile “{profile.Name}” applied. Skipped missing items: {string.Join(", ", errors)}");
            }

            return OperationResult.Ok($"Profile “{profile.Name}” applied.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not apply profile {Id}", profileId);
            return OperationResult.Fail($"Could not apply the profile: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<OperationResult> DeleteProfileAsync(string profileId)
    {
        lock (_store)
        {
            var profile = _store.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile == null)
            {
                return Task.FromResult(OperationResult.Fail("Profile not found."));
            }

            _store.Profiles.Remove(profile);
            _store.Schedule.RemoveAll(entry => entry.ProfileId == profileId);
            if (_store.ActiveProfileId == profileId)
            {
                _store.ActiveProfileId = null;
            }
        }

        // Prune _lastRuns for deleted profile's schedule entries
        var scheduleIds = _store.Schedule.Select(e => e.Id).ToHashSet();
        foreach (var key in _lastRuns.Keys.Where(k => !scheduleIds.Contains(k)).ToList())
        {
            _lastRuns.Remove(key);
        }

        SaveStore();
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(OperationResult.Ok("Profile deleted."));
    }

    public Task<IReadOnlyList<ProfileScheduleEntry>> GetScheduleAsync()
    {
        lock (_store)
        {
            var list = _store.Schedule
                .OrderBy(entry => entry.Time, StringComparer.Ordinal)
                .Select(entry => new ProfileScheduleEntry
                {
                    Id = entry.Id,
                    ProfileId = entry.ProfileId,
                    Time = entry.Time,
                    Days = entry.Days,
                    Enabled = entry.Enabled
                })
                .ToList();
            return Task.FromResult<IReadOnlyList<ProfileScheduleEntry>>(list);
        }
    }

    public Task<OperationResult> UpdateScheduleAsync(IReadOnlyList<ProfileScheduleEntry> entries)
    {
        lock (_store)
        {
            var validIds = _store.Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            var cleaned = new List<StoredScheduleEntry>();
            foreach (var entry in entries)
            {
                if (!validIds.Contains(entry.ProfileId))
                {
                    continue;
                }

                if (!TimeSpan.TryParse(entry.Time, out var time))
                {
                    continue;
                }

                cleaned.Add(new StoredScheduleEntry
                {
                    Id = string.IsNullOrWhiteSpace(entry.Id)
                        ? "schedule-" + Guid.NewGuid().ToString("N")[..8]
                        : entry.Id,
                    ProfileId = entry.ProfileId,
                    Time = time.ToString(@"hh\:mm"),
                    Days = string.IsNullOrWhiteSpace(entry.Days) ? "daily" : entry.Days,
                    Enabled = entry.Enabled
                });
            }

            _store.Schedule = cleaned;
        }

        SaveStore();
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(OperationResult.Ok("Schedule updated."));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scheduler?.Dispose();
        _storeFile.Dispose();
        _gate.Dispose();
    }

    private void UpdateSchedulerTimer()
    {
        if (_disposed)
        {
            return;
        }

        lock (_store)
        {
            var hasEnabled = _store.Schedule.Any(entry => entry.Enabled);
            if (hasEnabled)
            {
                // Start timer if not running
                if (_scheduler == null)
                {
                    _scheduler = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(20));
                }
            }
            else
            {
                // Stop timer if no enabled entries
                _scheduler?.Dispose();
                _scheduler = null;
            }
        }
    }

    private void Tick()
    {
        if (_disposed || _applying || _scheduler == null)
        {
            return;
        }

        try
        {
            var now = DateTime.Now;
            // Use integer minute bucket instead of string formatting
            var minuteBucket = now.Hour * 60 + now.Minute;
            var stamp = now.ToString("yyyyMMddHHmm");
            
            List<StoredScheduleEntry> due;
            lock (_store)
            {
                due = _store.Schedule
                    .Where(entry => entry.Enabled)
                    .Where(entry => ParseTimeToMinutes(entry.Time) == minuteBucket)
                    .Where(entry => MatchesDay(entry.Days, now.DayOfWeek))
                    .Where(entry => !_lastRuns.TryGetValue(entry.Id, out var last) || last != stamp)
                    .ToList();
            }

            if (due.Count == 0)
            {
                return;
            }

            _applying = true;
            _ = ApplyDueAsync(due, stamp);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Profile scheduler tick failed");
            _applying = false;
        }
    }

    private static int ParseTimeToMinutes(string time)
    {
        if (TimeSpan.TryParse(time, out var ts))
        {
            return ts.Hours * 60 + ts.Minutes;
        }
        return -1;
    }

    private async Task ApplyDueAsync(List<StoredScheduleEntry> due, string stamp)
    {
        try
        {
            foreach (var entry in due)
            {
                lock (_store)
                {
                    _lastRuns[entry.Id] = stamp;
                }

                var result = await ApplyProfileAsync(entry.ProfileId);
                if (!result.Success)
                {
                    _logger.LogWarning("Scheduled profile {Profile} failed: {Message}", entry.ProfileId, result.Message);
                }
            }
        }
        finally
        {
            _applying = false;
        }
    }

    private static bool MatchesDay(string days, DayOfWeek day)
    {
        if (string.IsNullOrWhiteSpace(days) ||
            days.Equals("daily", StringComparison.OrdinalIgnoreCase) ||
            days.Equals("everyday", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var token in days.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(token, out var index) && index == (int)day)
            {
                return true;
            }
        }

        return false;
    }

    private static ProfileInfo ToInfo(StoredProfile profile, bool isActive)
    {
        return new ProfileInfo
        {
            Id = profile.Id,
            Name = profile.Name,
            Description = profile.Description,
            CreatedAt = profile.CreatedAt,
            UpdatedAt = profile.UpdatedAt,
            IsActive = isActive,
            WallpaperCount = profile.Wallpapers.Count,
            WidgetCount = profile.Widgets.Count,
            TaskbarMode = profile.Taskbar.Mode.ToString()
        };
    }

    private void LoadStore()
    {
        _store = _storeFile.Load(new ProfileStore());
        try
        {
            foreach (var profile in _store.Profiles)
            {
                if (string.IsNullOrWhiteSpace(profile.Id))
                {
                    profile.Id = "profile-" + Guid.NewGuid().ToString("N")[..8];
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read saved profiles");
            _store = new ProfileStore();
        }
    }

    private void SaveStore()
    {
        lock (_store)
        {
            _storeFile.Save(_store);
        }
        UpdateSchedulerTimer();
    }

    private sealed class ProfileStore
    {
        public string? ActiveProfileId { get; set; }

        public List<StoredProfile> Profiles { get; set; } = new();

        public List<StoredScheduleEntry> Schedule { get; set; } = new();
    }

    private sealed class StoredProfile
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public string Theme { get; set; } = "system";

        public StoredTaskbar Taskbar { get; set; } = new();

        public List<StoredWallpaper> Wallpapers { get; set; } = new();

        public List<StoredWidget> Widgets { get; set; } = new();
    }

    private sealed class StoredWallpaper
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Path { get; set; } = string.Empty;

        public int MonitorIndex { get; set; }
    }

    private sealed class StoredWidget
    {
        public string Id { get; set; } = string.Empty;

        public int MonitorIndex { get; set; }

        public double X { get; set; }

        public double Y { get; set; }

        public double Width { get; set; }

        public double Height { get; set; }

        public double Opacity { get; set; } = 1;

        public bool ClickThrough { get; set; }

        public bool Locked { get; set; }

        public int Layer { get; set; } = 1;

        public Dictionary<string, string> Config { get; set; } = new();
    }

    private sealed class StoredTaskbar
    {
        public TaskbarMode Mode { get; set; } = TaskbarMode.None;

        public int Opacity { get; set; } = 100;

        public string Color { get; set; } = "#0B0F0C";

        public bool AutoHide { get; set; }

        public bool Visible { get; set; } = true;
    }

    private sealed class StoredScheduleEntry
    {
        public string Id { get; set; } = string.Empty;

        public string ProfileId { get; set; } = string.Empty;

        public string Time { get; set; } = "09:00";

        public string Days { get; set; } = "daily";

        public bool Enabled { get; set; } = true;
    }
}
