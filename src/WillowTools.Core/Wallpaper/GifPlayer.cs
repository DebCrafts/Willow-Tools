using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WillowTools.Core.Wallpaper;

/// <summary>
/// A dependency-free animated GIF player for WPF Image controls.
/// </summary>
public sealed class GifPlayer : IDisposable
{
    private readonly BitmapImage _image;
    private readonly DispatcherTimer _timer;
    private readonly IReadOnlyList<Frame> _frames;
    private int _index;
    private bool _isDisposed;

    public GifPlayer(string path)
    {
        var decoder = new GifBitmapDecoder(
            new Uri(path, UriKind.Absolute),
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);

        var frames = new List<Frame>();
        foreach (var frame in decoder.Frames)
        {
            var delay = GetDelay(frame);
            frames.Add(new Frame(frame, delay));
        }

        if (frames.Count == 0)
        {
            throw new InvalidOperationException("The GIF contains no frames.");
        }

        _frames = frames;
        _image = new BitmapImage();
        _image.BeginInit();
        _image.CacheOption = BitmapCacheOption.OnLoad;
        _image.UriSource = new Uri(path, UriKind.Absolute);
        _image.EndInit();
        _image.Freeze();

        _timer = new DispatcherTimer(DispatcherPriority.Render);
        _timer.Tick += OnTick;
        UpdateInterval();
    }

    public BitmapSource Current => _frames[_index].Image;

    public void Start()
    {
        _index = 0;
        UpdateInterval();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _index = (_index + 1) % _frames.Count;
        UpdateInterval();
    }

    private void UpdateInterval()
    {
        _timer.Interval = _frames[_index].Delay;
    }

    private static TimeSpan GetDelay(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata && metadata.ContainsQuery("/grctlext/Delay"))
            {
                var raw = metadata.GetQuery("/grctlext/Delay");
                if (raw is ushort centiseconds && centiseconds > 0)
                {
                    return TimeSpan.FromMilliseconds(centiseconds * 10);
                }
            }
        }
        catch
        {
            // Fall through to the default delay.
        }

        return TimeSpan.FromMilliseconds(90);
    }

    private sealed record Frame(BitmapSource Image, TimeSpan Delay);
}
