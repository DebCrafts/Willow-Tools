using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using WillowTools.Common.Services;

namespace WillowTools.Core.Services;

public class DisplayManager : IDisplayManager
{
    private readonly List<DisplayMonitor> _monitors = new();
    private readonly System.Threading.Timer? _monitorTimer;

    public event EventHandler<DisplayChangedEventArgs>? DisplayChanged;

    public DisplayManager()
    {
        RefreshMonitors();
        
        // Poll for display changes every 2 seconds
        _monitorTimer = new System.Threading.Timer(_ => CheckForDisplayChanges(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        
        // Also listen for WM_DISPLAYCHANGE
        SystemEvents.DisplaySettingsChanged += (_, _) => RefreshMonitors();
    }

    public Task<IReadOnlyList<DisplayMonitor>> GetMonitorsAsync()
    {
        return Task.FromResult<IReadOnlyList<DisplayMonitor>>(_monitors.AsReadOnly());
    }

    public Task<VirtualScreenBounds> GetVirtualScreenBoundsAsync()
    {
        var bounds = GetVirtualScreenBounds();
        return Task.FromResult(bounds);
    }

    private void RefreshMonitors()
    {
        var newMonitors = GetMonitorsFromScreenClass();
        var oldMonitors = _monitors.ToList();
        
        _monitors.Clear();
        _monitors.AddRange(newMonitors);
        
        // Detect changes
        DetectChanges(oldMonitors, newMonitors);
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
        var currentMonitors = GetMonitorsFromScreenClass();
        var oldMonitors = _monitors.ToList();
        
        if (MonitorsChanged(oldMonitors, currentMonitors))
        {
            _monitors.Clear();
            _monitors.AddRange(currentMonitors);
            DetectChanges(oldMonitors, currentMonitors);
        }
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