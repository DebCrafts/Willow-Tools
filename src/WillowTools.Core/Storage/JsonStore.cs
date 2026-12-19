using System.IO;
using System.Text.Json;
using System.Threading;

namespace WillowTools.Core.Storage;

/// <summary>
/// Small JSON file store used by Core services. Loads with a fallback value,
/// coalesces rapid saves with a short debounce, and replaces the file
/// atomically from a temporary sibling so a crash cannot leave it truncated.
/// </summary>
public sealed class JsonStore<T> : IDisposable where T : class
{
    private static readonly JsonSerializerOptions DefaultOptions = new() { WriteIndented = true };
    private static readonly TimeSpan DefaultSaveDelay = TimeSpan.FromMilliseconds(150);

    private readonly string _path;
    private readonly JsonSerializerOptions _options;
    private readonly Action<Exception>? _onLoadError;
    private readonly Action<Exception>? _onSaveError;
    private readonly TimeSpan _saveDelay;
    private readonly object _gate = new();
    private readonly System.Threading.Timer _timer;
    private string? _pendingJson;
    private bool _disposed;

    public JsonStore(
        string path,
        JsonSerializerOptions? options = null,
        Action<Exception>? onLoadError = null,
        Action<Exception>? onSaveError = null,
        TimeSpan? saveDelay = null)
    {
        _path = path;
        _options = options ?? DefaultOptions;
        _onLoadError = onLoadError;
        _onSaveError = onSaveError;
        _saveDelay = saveDelay ?? DefaultSaveDelay;
        _timer = new System.Threading.Timer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Reads the stored value, returning <paramref name="fallback"/> when the
    /// file does not exist or cannot be deserialized.
    /// </summary>
    public T Load(T fallback)
    {
        try
        {
            if (!File.Exists(_path))
            {
                return fallback;
            }

            var json = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<T>(json, _options) ?? fallback;
        }
        catch (Exception ex)
        {
            _onLoadError?.Invoke(ex);
            return fallback;
        }
    }

    /// <summary>
    /// Serializes the current value and schedules an atomic write. Rapid calls
    /// collapse into one write of the latest value.
    /// </summary>
    public void Save(T value)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(value, _options);
        }
        catch (Exception ex)
        {
            _onSaveError?.Invoke(ex);
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                TryWrite(json);
                return;
            }

            _pendingJson = json;
            _timer.Change(_saveDelay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Writes any pending snapshot immediately.
    /// </summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (_pendingJson == null)
            {
                return;
            }

            var json = _pendingJson;
            _pendingJson = null;
            TryWrite(json);
        }
    }

    private void TryWrite(string json)
    {
        try
        {
            WriteAtomic(json);
        }
        catch (Exception ex)
        {
            _onSaveError?.Invoke(ex);
        }
    }

    private void WriteAtomic(string json)
    {
        var tempPath = _path + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Leaving a stale temp file is harmless; the original file is untouched.
            }

            throw;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer.Dispose();
            if (_pendingJson != null)
            {
                var json = _pendingJson;
                _pendingJson = null;
                TryWrite(json);
            }
        }
    }
}
