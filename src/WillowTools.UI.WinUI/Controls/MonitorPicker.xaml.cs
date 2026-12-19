using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using WillowTools.Grpc.Client;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Controls;

/// <summary>
/// Shared display picker. Loads the connected displays in a stable order,
/// keeps the current selection across refreshes, and exposes the selected
/// monitor index for wallpaper, widget and taskbar actions.
/// </summary>
public sealed partial class MonitorPicker : UserControl
{
    private IReadOnlyList<MonitorOption>? _loadedOptions;

    public MonitorPicker()
    {
        InitializeComponent();
    }

    /// <summary>Raised when the selected display changes.</summary>
    public event EventHandler<SelectionChangedEventArgs>? SelectionChanged;

    public int SelectedMonitorIndex => (InnerPicker.SelectedItem as MonitorOption)?.Index ?? 0;

    /// <summary>
    /// Loads displays from Core and repopulates the picker while preserving the
    /// current selection. Returns the ordered display list for page summaries.
    /// </summary>
    public async Task<IReadOnlyList<GrpcCommon.DisplayMonitor>> LoadAsync(WillowClient client)
    {
        var selected = SelectedMonitorIndex;
        var displays = await client.GetDisplaysAsync();
        var options = displays
            .OrderBy(display => display.Index)
            .Select(display => new MonitorOption(display.Index, Ui.MonitorLabel(display)))
            .ToList();

        if (!OptionsEqual(_loadedOptions, options))
        {
            _loadedOptions = options;
            InnerPicker.ItemsSource = options;
            if (options.Count > 0)
            {
                InnerPicker.SelectedIndex = Math.Clamp(selected, 0, options.Count - 1);
            }
        }

        return displays;
    }

    private static bool OptionsEqual(
        IReadOnlyList<MonitorOption>? previous,
        IReadOnlyList<MonitorOption> current)
    {
        if (previous == null || previous.Count != current.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (previous[i].Index != current[i].Index ||
                !string.Equals(previous[i].Label, current[i].Label, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void OnInnerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SelectionChanged?.Invoke(this, e);
    }
}
