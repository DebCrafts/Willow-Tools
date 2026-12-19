using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class DisplayManager : IDisplayManager, IDisposable
{
    private readonly List<DisplayMonitor> _monitors = new();
    private IReadOnlyList<DisplayMonitor> _snapshot = Array.Empty<DisplayMonitor>();
    private readonly System.Threading.Timer? _monitorTimer;
    private readonly object _monitorLock = new();
    private readonly EventHandler _displaySettingsChangedHandler;
    private int _lastMonitorSignature;
    private bool _hasMonitorSnapshot;
    private volatile bool _disposed;

    public event EventHandler<DisplayChangedEventArgs>? DisplayChanged;

    public DisplayManager()
    {
        _displaySettingsChangedHandler = OnDisplaySettingsChanged;
        RefreshMonitors();
        
        // Poll for display changes every 5 seconds (slower fallback)
        _monitorTimer = new System.Threading.Timer(_ => CheckForDisplayChanges(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        
        // Also listen for WM_DISPLAYCHANGE as primary trigger
        SystemEvents.DisplaySettingsChanged += _displaySettingsChangedHandler;
    }

    public Task<IReadOnlyList<DisplayMonitor>> GetMonitorsAsync()
    {
        return Task.FromResult(Volatile.Read(ref _snapshot));
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        RefreshMonitors();
    }

    public Task<VirtualScreenBounds> GetVirtualScreenBoundsAsync()
    {
        var bounds = GetVirtualScreenBounds();
        return Task.FromResult(bounds);
    }

    private void RefreshMonitors()
    {
        if (_disposed)
        {
            return;
        }

        var newMonitors = GetMonitorsFromScreenClass();
        int newSignature = ComputeSignature(newMonitors);
        List<DisplayMonitor>? oldMonitors;

        lock (_monitorLock)
        {
            if (_hasMonitorSnapshot && newSignature == _lastMonitorSignature)
            {
                return; // No change
            }

            _hasMonitorSnapshot = true;
            oldMonitors = _monitors.ToList();
            _lastMonitorSignature = newSignature;
            
            _monitors.Clear();
            _monitors.AddRange(newMonitors);
            Volatile.Write(ref _snapshot, newMonitors.AsReadOnly());
        }

        // Detect changes outside the lock so handlers can query the manager safely.
        DetectChanges(oldMonitors, newMonitors);
    }

    private static int ComputeSignature(List<DisplayMonitor> monitors)
    {
        // Cheap signature: hash of count, bounds, primary, names
        unchecked
        {
            int hash = monitors.Count;
            foreach (var m in monitors)
            {
                hash = hash * 31 + m.DeviceName.GetHashCode();
                hash = hash * 31 + m.X.GetHashCode();
                hash = hash * 31 + m.Y.GetHashCode();
                hash = hash * 31 + m.Width.GetHashCode();
                hash = hash * 31 + m.Height.GetHashCode();
                hash = hash * 31 + m.IsPrimary.GetHashCode();
            }
            return hash;
        }
    }

    private List<DisplayMonitor> GetMonitorsFromScreenClass()
    {
        var monitors = new List<DisplayMonitor>();
        
        // Use Windows Forms Screen class
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var screen = screens[i];
            monitors.Add(new DisplayMonitor
            {
                DeviceName = screen.DeviceName,
                FriendlyName = $"Monitor {i + 1}" + (screen.Primary ? " (Primary)" : ""),
                Index = i,
                IsPrimary = screen.Primary,
                X = screen.Bounds.X,
                Y = screen.Bounds.Y,
                Width = screen.Bounds.Width,
                Height = screen.Bounds.Height,
                DpiScale = 1.0, // Would need P/Invoke to get actual DPI
                RefreshRate = 60,
                IsEnabled = true
            });
        }
        
        return monitors;
    }

    private VirtualScreenBounds GetVirtualScreenBounds()
    {
        var bounds = SystemInformation.VirtualScreen;
        return new VirtualScreenBounds
        {
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height
        };
    }

    private void CheckForDisplayChanges()
    {
        if (_disposed)
        {
            return;
        }

        var currentMonitors = GetMonitorsFromScreenClass();
        int newSignature = ComputeSignature(currentMonitors);
        List<DisplayMonitor>? oldMonitors = null;
        
        lock (_monitorLock)
        {
            if (!_hasMonitorSnapshot || newSignature != _lastMonitorSignature)
            {
                _hasMonitorSnapshot = true;
                oldMonitors = _monitors.ToList();
                _lastMonitorSignature = newSignature;
                
                _monitors.Clear();
                _monitors.AddRange(currentMonitors);
                Volatile.Write(ref _snapshot, currentMonitors.AsReadOnly());
            }
        }

        if (oldMonitors != null)
        {
            DetectChanges(oldMonitors, currentMonitors);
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
        SystemEvents.DisplaySettingsChanged -= _displaySettingsChangedHandler;
    }

    private bool MonitorsChanged(List<DisplayMonitor> oldMonitors, List<DisplayMonitor> newMonitors)
    {
        if (oldMonitors.Count != newMonitors.Count)
            return true;
        
        for (int i = 0; i < oldMonitors.Count; i++)
        {
            if (oldMonitors[i].DeviceName != newMonitors[i].DeviceName ||
                oldMonitors[i].Width != newMonitors[i].Width ||
                oldMonitors[i].Height != newMonitors[i].Height ||
                oldMonitors[i].X != newMonitors[i].X ||
                oldMonitors[i].Y != newMonitors[i].Y)
            {
                return true;
            }
        }
        
        return false;
    }

    private void DetectChanges(List<DisplayMonitor> oldMonitors, List<DisplayMonitor> newMonitors)
    {
        var oldDict = oldMonitors.ToDictionary(m => m.DeviceName);
        var newDict = newMonitors.ToDictionary(m => m.DeviceName);
        
        // Added
        foreach (var monitor in newMonitors)
        {
            if (!oldDict.ContainsKey(monitor.DeviceName))
            {
                DisplayChanged?.Invoke(this, new DisplayChangedEventArgs(monitor, DisplayChangeType.Added));
            }
        }
        
        // Removed
        foreach (var monitor in oldMonitors)
        {
            if (!newDict.ContainsKey(monitor.DeviceName))
            {
                DisplayChanged?.Invoke(this, new DisplayChangedEventArgs(monitor, DisplayChangeType.Removed));
            }
        }
        
        // Changed
        foreach (var monitor in newMonitors)
        {
            if (oldDict.TryGetValue(monitor.DeviceName, out var oldMonitor))
            {
                if (oldMonitor.Width != monitor.Width ||
                    oldMonitor.Height != monitor.Height ||
                    oldMonitor.X != monitor.X ||
                    oldMonitor.Y != monitor.Y)
                {
                    DisplayChanged?.Invoke(this, new DisplayChangedEventArgs(monitor, DisplayChangeType.Changed));
                }
            }
        }
    }
}