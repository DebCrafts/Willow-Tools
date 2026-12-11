using System.Collections.Concurrent;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class PlaybackService : IPlaybackService
{
    private readonly ConcurrentDictionary<int, bool> _playbackStates = new();

    public event EventHandler<PlaybackStateChangedEventArgs>? PlaybackStateChanged;

    public Task<OperationResult> PauseAllAsync()
    {
        foreach (var kvp in _playbackStates)
        {
            _playbackStates[kvp.Key] = false;
            PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(kvp.Key, false));
        }
        return Task.FromResult(OperationResult.Ok("All playback paused"));
    }

    public Task<OperationResult> ResumeAllAsync()
    {
        foreach (var kvp in _playbackStates)
        {
            _playbackStates[kvp.Key] = true;
            PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(kvp.Key, true));
        }
        return Task.FromResult(OperationResult.Ok("All playback resumed"));
    }

    public Task<OperationResult> PauseMonitorAsync(int monitorIndex)
    {
        _playbackStates[monitorIndex] = false;
        PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(monitorIndex, false));
        return Task.FromResult(OperationResult.Ok($"Playback paused on monitor {monitorIndex}"));
    }

    public Task<OperationResult> ResumeMonitorAsync(int monitorIndex)
    {
        _playbackStates[monitorIndex] = true;
        PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(monitorIndex, true));
        return Task.FromResult(OperationResult.Ok($"Playback resumed on monitor {monitorIndex}"));
    }

    public void SetPlaying(int monitorIndex, bool isPlaying)
    {
        if (_playbackStates.TryGetValue(monitorIndex, out var current) && current != isPlaying)
        {
            _playbackStates[monitorIndex] = isPlaying;
            PlaybackStateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(monitorIndex, isPlaying));
        }
        else if (!_playbackStates.ContainsKey(monitorIndex))
        {
            _playbackStates[monitorIndex] = isPlaying;
        }
    }
}