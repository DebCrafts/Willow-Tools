using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface IPlaybackService
{
    Task<OperationResult> PauseAllAsync();
    Task<OperationResult> ResumeAllAsync();
    Task<OperationResult> PauseMonitorAsync(int monitorIndex);
    Task<OperationResult> ResumeMonitorAsync(int monitorIndex);
    
    event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;
}

public record PlaybackStateChangedEventArgs(int MonitorIndex, bool IsPlaying);