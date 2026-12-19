using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WillowTools.Common;
using WillowTools.Common.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using GrpcCommon = WillowTools.Grpc.Common;
using CommonTaskbarMode = WillowTools.Common.Services.TaskbarMode;

namespace WillowTools.UI.WinUI;

/// <summary>
/// Small presentation helpers shared by the dashboard pages.
/// </summary>
internal static class Ui
{
    public static async Task ShowMessageAsync(FrameworkElement owner, string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = owner.XamlRoot,
                Title = title,
                Content = message,
                PrimaryButtonText = "Got it",
                DefaultButton = ContentDialogButton.Primary
            };

            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Shows a confirmation dialog and returns true only when the primary
    /// action was chosen. Defaults to the safe button so pressing Enter never
    /// deletes anything by accident.
    /// </summary>
    public static async Task<bool> ConfirmAsync(
        FrameworkElement owner,
        string title,
        string message,
        string primaryText = "Confirm",
        string closeText = "Cancel")
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = owner.XamlRoot,
                Title = title,
                Content = message,
                PrimaryButtonText = primaryText,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return false;
        }
    }

    /// <summary>
    /// Applies a result to a page status bar with the shared success/error
    /// severity mapping.
    /// </summary>
    public static void ShowStatus(InfoBar bar, bool success, string title, string message)
    {
        bar.Severity = success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        bar.Title = title;
        bar.Message = message;
        bar.IsOpen = true;
    }

    /// <summary>
    /// Sizes cards in a wrapping ItemsControl so whole columns fill the
    /// available width instead of leaving a ragged strip on the right.
    /// </summary>
    public static void FitCardColumns(
        ItemsControl items,
        double minItemWidth = 240,
        int maxColumns = 6,
        double gutter = 16)
    {
        if (items.ItemsPanelRoot is not ItemsWrapGrid panel)
        {
            return;
        }

        var available = items.ActualWidth - gutter;
        if (available < 200)
        {
            return;
        }

        var columns = Math.Clamp((int)Math.Floor(available / minItemWidth), 1, maxColumns);
        var itemWidth = available / columns;
        if (double.IsNaN(panel.ItemWidth) || Math.Abs(panel.ItemWidth - itemWidth) > 0.5)
        {
            panel.ItemWidth = itemWidth;
        }
    }

    private const int ThumbnailCacheLimit = 160;
    private static readonly object ThumbnailCacheSync = new();
    private static readonly Dictionary<ThumbnailCacheKey, LinkedListNode<ThumbnailCacheEntry>> ThumbnailCache = new();
    private static readonly LinkedList<ThumbnailCacheEntry> ThumbnailCacheLru = new();

    /// <summary>
    /// Loads a thumbnail image source, reusing a bounded last-used cache keyed
    /// by path, file stamp and decode width so repeated refreshes and selections
    /// do not decode the same image again.
    /// </summary>
    public static ImageSource? LoadThumbnail(string? path, int decodeWidth = 480)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        ThumbnailCacheKey key;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            key = new ThumbnailCacheKey(info.FullName, info.Length, info.LastWriteTimeUtc.Ticks, decodeWidth);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Thumbnail probe failed for {path}: {ex.Message}");
            return null;
        }

        lock (ThumbnailCacheSync)
        {
            if (ThumbnailCache.TryGetValue(key, out var cachedNode))
            {
                if (!ReferenceEquals(cachedNode, ThumbnailCacheLru.First))
                {
                    ThumbnailCacheLru.Remove(cachedNode);
                    ThumbnailCacheLru.AddFirst(cachedNode);
                }

                return cachedNode.Value.Image;
            }
        }

        try
        {
            var image = new BitmapImage
            {
                DecodePixelWidth = decodeWidth,
                UriSource = new Uri(path, UriKind.Absolute)
            };

            lock (ThumbnailCacheSync)
            {
                if (ThumbnailCache.TryGetValue(key, out var existingNode))
                {
                    return existingNode.Value.Image;
                }

                var node = new LinkedListNode<ThumbnailCacheEntry>(new ThumbnailCacheEntry(key, image));
                ThumbnailCacheLru.AddFirst(node);
                ThumbnailCache[key] = node;

                while (ThumbnailCache.Count > ThumbnailCacheLimit && ThumbnailCacheLru.Last is { } oldest)
                {
                    ThumbnailCacheLru.RemoveLast();
                    ThumbnailCache.Remove(oldest.Value.Key);
                }
            }

            return image;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Thumbnail load failed for {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Reconciles an observable card collection in place so retained cards keep
    /// their containers and only inserted, removed or reordered cards change.
    /// </summary>
    public static void SyncItems<T>(ObservableCollection<T> items, IReadOnlyList<T> desired)
        where T : class
    {
        if (desired.Count == 0)
        {
            if (items.Count > 0)
            {
                items.Clear();
            }

            return;
        }

        var desiredSet = new HashSet<T>(desired);
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(items[i]))
            {
                items.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var target = desired[i];
            if (i < items.Count && ReferenceEquals(items[i], target))
            {
                continue;
            }

            var existing = -1;
            for (var j = i + 1; j < items.Count; j++)
            {
                if (ReferenceEquals(items[j], target))
                {
                    existing = j;
                    break;
                }
            }

            if (existing >= 0)
            {
                items.Move(existing, i);
            }
            else
            {
                items.Insert(i, target);
            }
        }

        while (items.Count > desired.Count)
        {
            items.RemoveAt(items.Count - 1);
        }
    }

    public static string WallpaperTypeLabel(GrpcCommon.WallpaperType type)
    {
        return type switch
        {
            GrpcCommon.WallpaperType.Image => "Image",
            GrpcCommon.WallpaperType.Video => "Video",
            GrpcCommon.WallpaperType.Web => "Web",
            GrpcCommon.WallpaperType.Gif => "GIF",
            GrpcCommon.WallpaperType.Slideshow => "Slideshow",
            GrpcCommon.WallpaperType.Application => "Application",
            _ => "Wallpaper"
        };
    }

    public static string WallpaperGlyph(GrpcCommon.WallpaperType type)
    {
        return type switch
        {
            GrpcCommon.WallpaperType.Video => "\uE714",
            GrpcCommon.WallpaperType.Web => "\uE774",
            GrpcCommon.WallpaperType.Gif => "\uE91B",
            _ => "\uE91B"
        };
    }

    public static Brush CreateTileBrush(GrpcCommon.WallpaperInfo wallpaper)
    {
        var baseColor = ParseColor(
            wallpaper.Properties.TryGetValue("color", out var color) ? color : "#1B3527",
            ParseColor("#1B3527", Windows.UI.Color.FromArgb(255, 27, 53, 39)));

        if (wallpaper.Properties.TryGetValue("solid", out var solid) &&
            solid.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            var lighter = Windows.UI.Color.FromArgb(
                255,
                (byte)Math.Min(255, baseColor.R + 46),
                (byte)Math.Min(255, baseColor.G + 52),
                (byte)Math.Min(255, baseColor.B + 46));

            return new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = lighter, Offset = 0 },
                    new GradientStop { Color = baseColor, Offset = 1 }
                }
            };
        }

        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 22, 43, 31), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 12, 23, 16), Offset = 1 }
            }
        };
    }

    public static bool TryParseColor(string? text, out Windows.UI.Color color)
    {
        color = Windows.UI.Color.FromArgb(255, 11, 15, 12);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (!value.StartsWith('#'))
        {
            value = "#" + value;
        }

        if (value.Length != 7)
        {
            return false;
        }

        try
        {
            var r = byte.Parse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var g = byte.Parse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var b = byte.Parse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            color = Windows.UI.Color.FromArgb(255, r, g, b);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Windows.UI.Color ParseColor(string? text, Windows.UI.Color fallback)
    {
        return TryParseColor(text, out var color) ? color : fallback;
    }

    public static string FriendlyMode(CommonTaskbarMode mode)
    {
        return mode switch
        {
            CommonTaskbarMode.Clear => "Clear",
            CommonTaskbarMode.Blur => "Blur",
            CommonTaskbarMode.Acrylic => "Acrylic",
            CommonTaskbarMode.Fluent => "Fluent",
            CommonTaskbarMode.Color => "Solid tint",
            CommonTaskbarMode.Wallpaper => "Wallpaper tint",
            _ => "Windows default"
        };
    }

    public static IReadOnlyList<ModeOption> ModeOptions { get; } = new List<ModeOption>
    {
        new(CommonTaskbarMode.None, "Windows default", "The native taskbar, untouched."),
        new(CommonTaskbarMode.Clear, "Clear", "A clean, mostly transparent bar."),
        new(CommonTaskbarMode.Blur, "Blur", "Soft blur behind the taskbar."),
        new(CommonTaskbarMode.Acrylic, "Acrylic", "Translucent acrylic with a tint."),
        new(CommonTaskbarMode.Fluent, "Fluent", "Fluent acrylic, close to Windows 11."),
        new(CommonTaskbarMode.Color, "Solid tint", "A solid colour with your opacity."),
        new(CommonTaskbarMode.Wallpaper, "Wallpaper tint", "Blend the taskbar into the wallpaper.")
    };

    public static void OpenPath(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Opens a multi-select file picker started in the given library with
    /// the supplied extensions. Returns an empty list when cancelled.
    /// </summary>
    public static async Task<IReadOnlyList<StorageFile>> PickFilesAsync(
        PickerLocationId startLocation,
        IEnumerable<string> extensions,
        PickerViewMode viewMode = PickerViewMode.List)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = startLocation,
            ViewMode = viewMode
        };

        AddExtensions(picker.FileTypeFilter, extensions);
        InitializePicker(picker);
        return await picker.PickMultipleFilesAsync() ?? Array.Empty<StorageFile>();
    }

    /// <summary>
    /// Opens a single-select file picker. Returns null when cancelled.
    /// </summary>
    public static async Task<StorageFile?> PickFileAsync(
        PickerLocationId startLocation,
        params string[] extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = startLocation };
        AddExtensions(picker.FileTypeFilter, extensions);
        InitializePicker(picker);
        return await picker.PickSingleFileAsync();
    }

    /// <summary>
    /// Opens a folder picker. Returns null when cancelled.
    /// </summary>
    public static async Task<StorageFolder?> PickFolderAsync(
        PickerLocationId startLocation = PickerLocationId.DocumentsLibrary)
    {
        var picker = new FolderPicker { SuggestedStartLocation = startLocation };
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);
        return await picker.PickSingleFolderAsync();
    }

    /// <summary>
    /// Opens a save picker with one file type choice. Returns null when
    /// cancelled.
    /// </summary>
    public static async Task<StorageFile?> PickSaveFileAsync(
        string suggestedFileName,
        string typeLabel,
        PickerLocationId startLocation,
        params string[] extensions)
    {
        var picker = new FileSavePicker
        {
            SuggestedFileName = suggestedFileName,
            SuggestedStartLocation = startLocation
        };

        var filters = extensions
            .Select(extension => extension.StartsWith('.') ? extension : "." + extension)
            .ToArray();
        picker.FileTypeChoices.Add(typeLabel, filters);
        InitializePicker(picker);
        return await picker.PickSaveFileAsync();
    }

    private static void AddExtensions(IList<string> filters, IEnumerable<string> extensions)
    {
        foreach (var extension in extensions)
        {
            var value = extension.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (!value.StartsWith('.'))
            {
                value = "." + value;
            }

            if (!filters.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                filters.Add(value);
            }
        }
    }

    private static void InitializePicker(object picker)
    {
        var window = ((App)Application.Current).MainWindowInstance;
        if (window != null)
        {
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        }
    }

    public static string MonitorLabel(GrpcCommon.DisplayMonitor monitor)
    {
        var primary = monitor.IsPrimary ? " · primary" : string.Empty;
        return $"Display {monitor.Index + 1} · {monitor.Width}×{monitor.Height}{primary}";
    }

    public static string AppDataPath => AppPaths.AppData;

    public static string WallpaperPath => AppPaths.WallpaperLibrary;

    /// <summary>
    /// Simple debouncer for delaying repeated actions (slider drag, text input, etc.).
    /// Call Start() on each change; the callback fires only after the quiet period.
    /// </summary>
    public sealed class Debouncer
    {
        private readonly DispatcherQueueTimer _timer;
        private readonly TimeSpan _delay;
        private Action? _callback;

        public Debouncer(TimeSpan delay)
        {
            _delay = delay;
            _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.Interval = delay;
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) =>
            {
                var callback = _callback;
                _callback = null;
                callback?.Invoke();
            };
        }

        public bool IsRunning => _timer.IsRunning;

        public void Start(Action callback)
        {
            _callback = callback;
            _timer.Stop();
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            _callback = null;
        }

        public void Flush()
        {
            _timer.Stop();
            var callback = _callback;
            _callback = null;
            callback?.Invoke();
        }
    }

    private readonly record struct ThumbnailCacheKey(
        string Path,
        long Length,
        long LastWriteTicks,
        int DecodeWidth);

    private sealed record ThumbnailCacheEntry(ThumbnailCacheKey Key, ImageSource Image);

    /// <summary>
    /// Executes a Core call with the standard try/catch + result.Success
    /// pattern. Shows error/success status via the provided InfoBar.
    /// </summary>
    /// <param name="statusBar">The page's status bar for messages.</param>
    /// <param name="errorTitle">Title used when the call fails (result.Success==false or exception).</param>
    /// <param name="action">The async Core call returning an OperationResult.</param>
    /// <param name="successTitle">Optional title shown on success.</param>
    /// <param name="successMessage">Optional message shown on success (default: result.Message).</param>
    /// <param name="onSuccess">Optional callback after a successful result (e.g., RefreshAsync).</param>
    /// <returns>True if the Core call succeeded; false otherwise.</returns>
    public static async Task<bool> RunCoreAsync(
        InfoBar statusBar,
        string errorTitle,
        Func<Task<OperationResult>> action,
        string? successTitle = null,
        string? successMessage = null,
        Func<Task>? onSuccess = null)
    {
        try
        {
            var result = await action();
            if (!result.Success)
            {
                ShowStatus(statusBar, false, errorTitle, result.Message);
                return false;
            }

            if (successTitle != null)
            {
                ShowStatus(statusBar, true, successTitle, successMessage ?? result.Message);
            }

            if (onSuccess != null)
            {
                await onSuccess();
            }

            return true;
        }
        catch (Exception ex)
        {
            ShowStatus(statusBar, false, "Could not reach Willow Core", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Overload without a success callback — just shows success status if provided.
    /// </summary>
    public static async Task<bool> RunCoreAsync(
        InfoBar statusBar,
        string errorTitle,
        Func<Task<OperationResult>> action,
        string? successTitle,
        string? successMessage)
        => await RunCoreAsync(statusBar, errorTitle, action, successTitle, successMessage, null);

    /// <summary>
    /// Overload for fire-and-forget calls where only errors are shown.
    /// </summary>
    public static async Task<bool> RunCoreAsync(
        InfoBar statusBar,
        string errorTitle,
        Func<Task<OperationResult>> action)
        => await RunCoreAsync(statusBar, errorTitle, action, null, null, null);

    /// <summary>
    /// Encapsulates bulk-selection mode for a collection of selectable cards.
    /// Handles mode toggle, item selection, delete button state, count display,
    /// and delegates the confirmed bulk deletion back to the page.
    /// </summary>
    /// <typeparam name="T">Card item type implementing ISelectableCardItem.</typeparam>
    public sealed class SelectionController<T> where T : ISelectableCardItem
    {
        private readonly ObservableCollection<T> _items;
        private readonly HashSet<string> _selectedIds;
        private readonly Button _selectModeButton;
        private readonly Button _deleteSelectedButton;
        private readonly TextBlock _countText;
        private readonly int _compactThreshold;
        private readonly Func<Task> _onSelectionChanged;
        private readonly Func<IReadOnlyList<T>, Task<bool>> _deleteAction;
        private readonly Func<double> _getActualWidth;
        private bool _selectionMode;

        public bool SelectionMode => _selectionMode;

        public SelectionController(
            ObservableCollection<T> items,
            HashSet<string> selectedIds,
            Button selectModeButton,
            Button deleteSelectedButton,
            TextBlock countText,
            int compactThreshold,
            Func<Task> onSelectionChanged,
            Func<IReadOnlyList<T>, Task<bool>> deleteAction,
            Func<double> getActualWidth)
        {
            _items = items;
            _selectedIds = selectedIds;
            _selectModeButton = selectModeButton;
            _deleteSelectedButton = deleteSelectedButton;
            _countText = countText;
            _compactThreshold = compactThreshold;
            _onSelectionChanged = onSelectionChanged;
            _deleteAction = deleteAction;
            _getActualWidth = getActualWidth;
        }

        public void ToggleSelectionMode()
        {
            if (_selectionMode)
            {
                ExitSelectionMode();
                return;
            }

            _selectionMode = true;
            _selectedIds.Clear();
            foreach (var item in _items)
            {
                item.IsSelectionMode = true;
            }

            _onSelectionChanged?.Invoke();
            UpdateSelectionUi();
        }

        public void ExitSelectionMode()
        {
            _selectionMode = false;
            _selectedIds.Clear();
            foreach (var item in _items)
            {
                item.IsSelected = false;
                item.IsSelectionMode = false;
            }

            _selectModeButton.Content = "Select";
            _deleteSelectedButton.IsEnabled = false;
            _onSelectionChanged?.Invoke();
            UpdateSelectionUi();
        }

        public void ToggleSelection(T item)
        {
            item.IsSelected = !item.IsSelected;
            if (item.IsSelected)
            {
                _selectedIds.Add(item.Id);
            }
            else
            {
                _selectedIds.Remove(item.Id);
            }

            UpdateSelectionUi();
        }

        public void UpdateSelectionUi()
        {
            var count = _selectedIds.Count;
            var actualWidth = _getActualWidth?.Invoke() ?? 800;
            var compact = actualWidth < _compactThreshold;

            _selectModeButton.Content = _selectionMode ? "Cancel" : "Select";

            if (compact)
            {
                _deleteSelectedButton.Content = count == 0 ? "Delete" : $"Delete ({count})";
            }
            else
            {
                _deleteSelectedButton.Content = count == 0 ? "Delete selected" : $"Delete selected ({count})";
            }

            _deleteSelectedButton.IsEnabled = _selectionMode && count > 0;

            if (_selectionMode)
            {
                _countText.Text = count == 1 ? "1 selected" : $"{count} selected";
            }
        }

        public async Task DeleteSelectedAsync()
        {
            if (!_selectionMode)
            {
                return;
            }

            var selected = _items.Where(item => item.IsSelected).ToList();
            if (selected.Count == 0)
            {
                return;
            }

            var success = await _deleteAction(selected);
            if (success)
            {
                ExitSelectionMode();
            }
        }

        public void HandleFilterChange(ISet<string> deletableIds)
        {
            if (!_selectionMode)
            {
                return;
            }

            _selectedIds.RemoveWhere(id => !deletableIds.Contains(id));
            foreach (var item in _items)
            {
                if (!deletableIds.Contains(item.Id))
                {
                    item.IsSelected = false;
                }
            }
            UpdateSelectionUi();
        }
    }
}

public sealed class ModeOption
{
    public ModeOption(CommonTaskbarMode value, string label, string description)
    {
        Value = value;
        Label = label;
        Description = description;
    }

    public CommonTaskbarMode Value { get; }

    public string Label { get; }

    public string Description { get; }
}

public sealed class MonitorOption
{
    public MonitorOption(int index, string label)
    {
        Index = index;
        Label = label;
    }

    public int Index { get; }

    public string Label { get; }
}

public interface ISelectableCardItem
{
    string Id { get; }
    string Name { get; }
    bool CanDelete { get; }
    bool IsSelectionMode { get; set; }
    bool IsSelected { get; set; }
}

public abstract class SelectableCardItem : INotifyPropertyChanged, ISelectableCardItem
{
    private static readonly Brush SelectionBadgeSelectedBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 143, 203, 161));
    private static readonly Brush SelectionBadgeIdleBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(214, 11, 22, 15));
    private static readonly Brush SelectionGlyphSelectedBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 11, 22, 15));
    private static readonly Brush SelectionGlyphIdleBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 191, 225, 200));

    private bool _isSelectionMode;
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Id { get; init; }

    public required string Name { get; init; }

    public bool CanDelete { get; init; }

    public bool IsSelectionMode
    {
        get => _isSelectionMode;
        set
        {
            if (_isSelectionMode == value)
            {
                return;
            }

            _isSelectionMode = value;
            Notify(nameof(IsSelectionMode));
            Notify(nameof(SelectionVisibility));
            Notify(nameof(DeleteVisibility));
            OnSelectionStateChanged();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            Notify(nameof(IsSelected));
            Notify(nameof(SelectionCheckVisibility));
            Notify(nameof(SelectionBadgeBrush));
            Notify(nameof(SelectionGlyphBrush));
            Notify(nameof(CardBorderThickness));
            OnSelectionStateChanged();
        }
    }

    public Visibility SelectionVisibility => IsSelectionMode && CanDelete
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility SelectionCheckVisibility => IsSelected
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility DeleteVisibility => CanDelete && !IsSelectionMode
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Brush SelectionBadgeBrush => IsSelected
        ? SelectionBadgeSelectedBrush
        : SelectionBadgeIdleBrush;

    public Brush SelectionGlyphBrush => IsSelected
        ? SelectionGlyphSelectedBrush
        : SelectionGlyphIdleBrush;

    public Thickness CardBorderThickness => IsSelected ? new Thickness(2) : new Thickness(1);

    protected virtual void OnSelectionStateChanged()
    {
    }

    protected void Notify([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class WallpaperCardItem : SelectableCardItem
{
    private static readonly Brush CardSelectedBorderBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 143, 203, 161));
    private static readonly Brush CardActiveBorderBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(150, 143, 203, 161));
    private static readonly Brush CardIdleBorderBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(34, 255, 255, 255));

    private ImageSource? _thumbnail;
    private string? _thumbnailPath;
    private bool _isActive;

    public required string TypeLabel { get; init; }
    public required string Glyph { get; init; }
    public required GrpcCommon.WallpaperType WallpaperType { get; init; }
    public required string SourcePath { get; init; }
    public string? ThumbnailPath
    {
        get => _thumbnailPath;
        set
        {
            if (string.Equals(_thumbnailPath, value, StringComparison.Ordinal))
            {
                return;
            }

            _thumbnailPath = value;
            Notify();
        }
    }
    public string? WebUrl { get; set; }
    public int MonitorIndex { get; set; }
    public bool IsSolid { get; init; }
    public bool IsVideo => WallpaperType == GrpcCommon.WallpaperType.Video;
    public bool IsGif => WallpaperType == GrpcCommon.WallpaperType.Gif;
    public bool HasLivePreview => IsVideo || IsGif;
    public WallpaperAdjustmentState Adjustments { get; init; } = new();
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value))
            {
                return;
            }

            _thumbnail = value;
            Notify();
            Notify(nameof(ThumbnailVisibility));
            Notify(nameof(GlyphVisibility));
        }
    }
    public Visibility ThumbnailVisibility => Thumbnail == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GlyphVisibility => Thumbnail == null ? Visibility.Visible : Visibility.Collapsed;
    public Brush TileBrush { get; init; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 43, 31));
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }

            _isActive = value;
            Notify();
            Notify(nameof(ActiveVisibility));
            Notify(nameof(RemoveVisibility));
            Notify(nameof(ApplyVisibility));
            Notify(nameof(CardBorderBrush));
        }
    }
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ApplyVisibility => IsActive ? Visibility.Collapsed : Visibility.Visible;
    public Brush CardBorderBrush => IsSelected
        ? CardSelectedBorderBrush
        : IsActive
            ? CardActiveBorderBrush
            : CardIdleBorderBrush;
    protected override void OnSelectionStateChanged()
    {
        Notify(nameof(CardBorderBrush));
    }

    public string TypeBadge => IsSolid
        ? "COLOUR"
        : WallpaperType switch
        {
            GrpcCommon.WallpaperType.Video => "VIDEO",
            GrpcCommon.WallpaperType.Web => "WEB",
            GrpcCommon.WallpaperType.Gif => "GIF",
            GrpcCommon.WallpaperType.Slideshow => "SLIDESHOW",
            GrpcCommon.WallpaperType.Application => "APP",
            _ => "IMAGE"
        };
    public string TypeGlyph => Glyph;
}

public sealed class WidgetCardItem : SelectableCardItem
{
    private static readonly Brush CardSelectedBorderBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 143, 203, 161));
    private static readonly Brush CardActiveBorderBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(150, 143, 203, 161));
    private static readonly Brush CardIdleBorderBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(34, 255, 255, 255));
    private static readonly Brush StatusActiveBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 143, 203, 161));
    private static readonly Brush StatusIdleBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(255, 147, 169, 154));

    private bool _isActive;

    public required string Description { get; init; }
    public required string TypeLabel { get; init; }
    public required string Glyph { get; init; }
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }

            _isActive = value;
            Notify();
            Notify(nameof(ButtonText));
            Notify(nameof(StatusLabel));
            Notify(nameof(ActiveVisibility));
            Notify(nameof(LiveVisibility));
            Notify(nameof(CardBorderBrush));
            Notify(nameof(StatusBrush));
        }
    }
    public string ButtonText => IsActive ? "Remove" : "Add to desktop";
    public string StatusLabel => IsActive ? "Live on the desktop" : "Ready to add";
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LiveVisibility => IsActive && !IsSelectionMode ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StatusVisibility => CanDelete ? Visibility.Collapsed : Visibility.Visible;
    public Brush CardBorderBrush => IsSelected
        ? CardSelectedBorderBrush
        : IsActive
            ? CardActiveBorderBrush
            : CardIdleBorderBrush;
    public Brush StatusBrush => IsActive ? StatusActiveBrush : StatusIdleBrush;

    protected override void OnSelectionStateChanged()
    {
        Notify(nameof(LiveVisibility));
        Notify(nameof(CardBorderBrush));
    }
}
