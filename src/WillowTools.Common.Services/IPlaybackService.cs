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
    
    event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;
}

public record PlaybackStateChangedEventArgs(int MonitorIndex, bool IsPlaying);