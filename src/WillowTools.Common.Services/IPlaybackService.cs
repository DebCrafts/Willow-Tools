using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface IPlaybackService
{
    Task<OperationResult> PauseAllAsync();
    Task<OperationResult> ResumeAllAsync();
    Task<OperationResult> PauseMonitorAsync(int monitorIndex);
    Task<OperationResult> ResumeMonitorAsync(int monitorIndex);

    /// <summary>
    /// Returns the effective playback state for a monitor, taking manual
    /// pauses and the fullscreen/battery policy into account.
    /// </summary>
    bool IsPlaying(int monitorIndex);

    /// <summary>
    /// Reports how many animated live wallpapers are currently on screen so
    /// policy evaluation and fallback polling only run while they are needed.
    /// </summary>
    void SetLiveWallpaperCount(int count);
    
    event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;
}

public record PlaybackStateChangedEventArgs(int MonitorIndex, bool IsPlaying);