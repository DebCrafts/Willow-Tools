using System.Windows.Threading;

namespace WillowTools.Core.Widgets;

/// <summary>
/// Runs an async callback on a dispatcher interval and stops cleanly when
/// disposed. Shared by timed widget views and the desktop visibility poll.
/// </summary>
internal sealed class DispatcherTicker : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Func<Task> _onTick;
    private bool _disposed;

    public DispatcherTicker(Func<Task> onTick, TimeSpan? interval = null)
    {
        _onTick = onTick;
        _timer = new DispatcherTimer();
        if (interval.HasValue)
        {
            _timer.Interval = interval.Value;
        }

        _timer.Tick += OnTick;
    }

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        await _onTick();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
