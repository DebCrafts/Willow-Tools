using System.Windows.Threading;

namespace WillowTools.Core.Widgets;

public partial class ClockWidgetView : System.Windows.Controls.UserControl, IDisposable
{
    private readonly DispatcherTimer _timer;

    public ClockWidgetView()
    {
        InitializeComponent();
        Update();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Update();
        _timer.Start();
    }

    private void Update()
    {
        var now = DateTime.Now;
        TimeText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("dddd, d MMMM");
    }

    public void Dispose()
    {
        _timer.Stop();
    }
}
