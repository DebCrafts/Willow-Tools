using System.Collections.Concurrent;
using System.Diagnostics;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class WatchdogService : IWatchdogService
{
    private readonly ConcurrentDictionary<string, ProcessInfo> _processes = new();
    private readonly System.Threading.Timer? _monitorTimer;

    public event EventHandler<ProcessCrashedEventArgs>? ProcessCrashed;

    public WatchdogService()
    {
        _monitorTimer = new System.Threading.Timer(CheckProcesses, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public Task StartMonitoringAsync()
    {
        return Task.CompletedTask;
    }

    public Task StopMonitoringAsync()
    {
        _monitorTimer?.Dispose();
        return Task.CompletedTask;
    }

    public void RegisterProcess(string name, int processId)
    {
        _processes[name] = new ProcessInfo
        {
            Name = name,
            ProcessId = processId,
            StartTime = DateTime.UtcNow,
            LastCheck = DateTime.UtcNow
        };
    }

    public void UnregisterProcess(string name)
    {
        _processes.TryRemove(name, out _);
    }

    private void CheckProcesses(object? state)
    {
        foreach (var kvp in _processes)
        {
            var info = kvp.Value;
            
            try
            {
                var process = Process.GetProcessById(info.ProcessId);
                if (process.HasExited)
                {
                    HandleProcessExit(info);
                }
                else
                {
                    info.LastCheck = DateTime.UtcNow;
                }
            }
            catch (ArgumentException)
            {
                // Process not found - crashed
                HandleProcessExit(info);
            }
            catch (Exception ex)
            {
                HandleProcessError(info, ex.Message);
            }
        }
    }

    private void HandleProcessExit(ProcessInfo info)
    {
        _processes.TryRemove(info.Name, out _);
        ProcessCrashed?.Invoke(this, new ProcessCrashedEventArgs(info.Name, info.ProcessId, "Process exited unexpectedly"));
    }

    private void HandleProcessError(ProcessInfo info, string error)
    {
        _processes.TryRemove(info.Name, out _);
        ProcessCrashed?.Invoke(this, new ProcessCrashedEventArgs(info.Name, info.ProcessId, error));
    }

    private class ProcessInfo
    {
        public required string Name { get; init; }
        public int ProcessId { get; init; }
        public DateTime StartTime { get; init; }
        public DateTime LastCheck { get; set; }
    }
}