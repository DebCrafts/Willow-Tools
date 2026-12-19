namespace WillowTools.Core.Widgets;

/// <summary>
/// Base class for widget views that refresh on a fixed dispatcher interval.
/// Handles starting, stopping and disposing the timer so each view only
/// provides its interval and update hook.
/// </summary>
public abstract class TimedWidgetView : System.Windows.Controls.UserControl, IDisposable
{
    private readonly DispatcherTicker _ticker;
    private bool _disposed;

    protected TimedWidgetView()
    {
        _ticker = new DispatcherTicker(UpdateAsync);
    }

    protected bool IsDisposed => _disposed;

    /// <summary>
    /// Starts periodic refreshes. When <paramref name="updateImmediately"/>
    /// is true the view is updated once before the first timer tick.
    /// </summary>
    protected void StartTimer(TimeSpan interval, bool updateImmediately = true)
    {
        _ticker.Interval = interval;
        if (updateImmediately)
        {
            _ = UpdateAsync();
        }

        _ticker.Start();
    }

    /// <summary>
    /// Refreshes the widget from its data source. Called initially (when
    /// requested) and on every timer tick.
    /// </summary>
    protected abstract Task UpdateAsync();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ticker.Dispose();
        GC.SuppressFinalize(this);
    }
}
