using System.Collections.Concurrent;
using System.Diagnostics;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class WatchdogService : IWatchdogService, IDisposable
{
    private readonly ConcurrentDictionary<string, ProcessEntry> _processes = new();
    private readonly System.Threading.Timer? _monitorTimer;
    private bool _disposed;

    public event EventHandler<ProcessCrashedEventArgs>? ProcessCrashed;

    public WatchdogService()
    {
        // Poll every 5 seconds as fallback; primary detection via Exited events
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
        if (_disposed)
        {
            return;
        }

        var entry = new ProcessEntry(name, processId);
        try
        {
            var process = Process.GetProcessById(processId);
            entry.Process = process;
            entry.ExitedHandler = (_, _) => HandleProcessExit(entry);
            process.EnableRaisingEvents = true;
            process.Exited += entry.ExitedHandler;
        }
        catch (ArgumentException)
        {
            // Process already exited; the polling fallback will report it.
        }
        catch (Exception)
        {
            // Could not attach, will be caught by polling.
        }

        if (_processes.TryGetValue(name, out var previous))
        {
            DetachAndDispose(previous);
        }

        _processes[name] = entry;
    }

    public void UnregisterProcess(string name)
    {
        if (_processes.TryRemove(name, out var entry))
        {
            DetachAndDispose(entry);
        }
    }

    private void CheckProcesses(object? state)
    {
        if (_disposed)
        {
            return;
        }

        foreach (var kvp in _processes)
        {
            var entry = kvp.Value;
            if (entry.Removed)
            {
                continue;
            }

            try
            {
                var process = entry.Process;
                if (process == null)
                {
                    // The process was already gone when registration was attempted.
                    HandleProcessExit(entry);
                    continue;
                }

                if (process.HasExited)
                {
                    HandleProcessExit(entry);
                }
            }
            catch (ArgumentException)
            {
                // Process not found - crashed
                HandleProcessExit(entry);
            }
            catch (ObjectDisposedException)
            {
                // Entry was removed while checking.
            }
            catch (Exception ex)
            {
                HandleProcessError(entry, ex.Message);
            }
        }
    }

    private void HandleProcessExit(ProcessEntry entry)
    {
        if (_disposed || !TryRemoveEntry(entry))
        {
            return;
        }

        entry.Removed = true;
        DetachAndDispose(entry);
        ProcessCrashed?.Invoke(this, new ProcessCrashedEventArgs(entry.Name, entry.ProcessId, "Process exited unexpectedly"));
    }

    private void HandleProcessError(ProcessEntry entry, string error)
    {
        if (_disposed || !TryRemoveEntry(entry))
        {
            return;
        }

        entry.Removed = true;
        DetachAndDispose(entry);
        ProcessCrashed?.Invoke(this, new ProcessCrashedEventArgs(entry.Name, entry.ProcessId, error));
    }

    private bool TryRemoveEntry(ProcessEntry entry)
    {
        return ((ICollection<KeyValuePair<string, ProcessEntry>>)_processes)
            .Remove(new KeyValuePair<string, ProcessEntry>(entry.Name, entry));
    }

    private void DetachAndDispose(ProcessEntry entry)
    {
        var process = entry.Process;
        if (process == null)
        {
            return;
        }

        entry.Process = null;
        var handler = entry.ExitedHandler;
        entry.ExitedHandler = null;

        try
        {
            if (handler != null)
            {
                process.Exited -= handler;
            }
        }
        catch
        {
        }

        try
        {
            process.Dispose();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _monitorTimer?.Dispose();

        foreach (var kvp in _processes)
        {
            if (_processes.TryRemove(kvp.Key, out var entry))
            {
                entry.Removed = true;
                DetachAndDispose(entry);
            }
        }
    }

    private sealed class ProcessEntry
    {
        public ProcessEntry(string name, int processId)
        {
            Name = name;
            ProcessId = processId;
        }

        public string Name { get; }

        public int ProcessId { get; }

        public Process? Process { get; set; }

        public EventHandler? ExitedHandler { get; set; }

        public volatile bool Removed;
    }
}
