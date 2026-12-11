using System.Threading.Tasks;

namespace WillowTools.Common.Services;

public interface IWatchdogService
{
    Task StartMonitoringAsync();
    Task StopMonitoringAsync();
    void RegisterProcess(string name, int processId);
    void UnregisterProcess(string name);
    
    event EventHandler<ProcessCrashedEventArgs>? ProcessCrashed;
}

public record ProcessCrashedEventArgs(string Name, int ProcessId, string? ErrorMessage);