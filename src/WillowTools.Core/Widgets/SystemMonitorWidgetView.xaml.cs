using System.Windows;
using System.Windows.Threading;

namespace WillowTools.Core.Widgets;

public partial class SystemMonitorWidgetView : System.Windows.Controls.UserControl, IDisposable
{
    private readonly DispatcherTimer _timer;
    private double _cpu;
    private double _ram;
    private double _disk;

    public SystemMonitorWidgetView()
    {
        InitializeComponent();
        Update();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += (_, _) => Update();
        _timer.Start();
    }

    private void Update()
    {
        var snapshot = SystemMetrics.Capture();
        _cpu = snapshot.CpuPercent;
        _ram = snapshot.RamPercent;
        _disk = snapshot.DiskPercent;

        CpuText.Text = $"{snapshot.CpuPercent:0}%";
        RamText.Text = $"{snapshot.RamUsedGb:0.0} / {snapshot.RamTotalGb:0.0} GB";
        DiskText.Text = $"{snapshot.DiskFreeGb:0} GB free";

        HeadlineText.Text = snapshot.CpuPercent switch
        {
            < 8 => "Everything is calm.",
            < 30 => "Running smoothly.",
            < 65 => "Keeping busy.",
            _ => "Working hard."
        };

        UpdateBars();
    }

    private void OnBarAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateBars();
    }

    private void UpdateBars()
    {
        CpuBar.Width = Math.Max(0, (CpuBar.Parent as FrameworkElement)?.ActualWidth * _cpu / 100.0 ?? 0);
        RamBar.Width = Math.Max(0, (RamBar.Parent as FrameworkElement)?.ActualWidth * _ram / 100.0 ?? 0);
        DiskBar.Width = Math.Max(0, (DiskBar.Parent as FrameworkElement)?.ActualWidth * _disk / 100.0 ?? 0);
    }

    public void Dispose()
    {
        _timer.Stop();
    }
}
