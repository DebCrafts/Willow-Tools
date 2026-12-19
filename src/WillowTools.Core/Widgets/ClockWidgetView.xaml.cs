namespace WillowTools.Core.Widgets;

public partial class ClockWidgetView : TimedWidgetView
{
    public ClockWidgetView()
    {
        InitializeComponent();
        StartTimer(TimeSpan.FromSeconds(1));
    }

    protected override Task UpdateAsync()
    {
        var now = DateTime.Now;
        TimeText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("dddd, d MMMM");
        return Task.CompletedTask;
    }
}
