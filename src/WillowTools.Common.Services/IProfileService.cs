using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace WillowTools.Common.Services;

/// <summary>
/// Saves and restores complete desktop setups: wallpapers, widgets, taskbar
/// styling and theme. Profiles can also be scheduled to switch automatically.
/// </summary>
public interface IProfileService
{
    /// <summary>Lists saved profiles.</summary>
    Task<IReadOnlyList<ProfileInfo>> GetProfilesAsync();

    /// <summary>Captures the current desktop setup as a named profile.</summary>
    Task<OperationResult> SaveProfileAsync(string name, string? description = null);

    /// <summary>Applies a saved profile to the desktop.</summary>
    Task<OperationResult> ApplyProfileAsync(string profileId);

    /// <summary>Deletes a saved profile.</summary>
    Task<OperationResult> DeleteProfileAsync(string profileId);

    /// <summary>Returns automatic profile switches.</summary>
    Task<IReadOnlyList<ProfileScheduleEntry>> GetScheduleAsync();

    /// <summary>Replaces the automatic profile switch schedule.</summary>
    Task<OperationResult> UpdateScheduleAsync(IReadOnlyList<ProfileScheduleEntry> entries);

    /// <summary>Raised after profiles or the schedule change.</summary>
    event EventHandler? ProfilesChanged;
}

/// <summary>A saved desktop setup.</summary>
public record ProfileInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public bool IsActive { get; init; }
    public int WallpaperCount { get; init; }
    public int WidgetCount { get; init; }
    public string TaskbarMode { get; init; } = "None";
}

/// <summary>An automatic profile switch.</summary>
public record ProfileScheduleEntry
{
    public required string Id { get; init; }
    public required string ProfileId { get; init; }
    public required string Time { get; init; }
    public string Days { get; init; } = "daily";
    public bool Enabled { get; init; } = true;
}
