using System.Windows;

namespace WillowTools.WidgetSDK;

/// <summary>
/// Contract for a Willow widget plugin. Implement this interface in a WPF
/// class library, build it against <c>WillowTools.WidgetSDK</c>, then drop the
/// DLL into <c>%LOCALAPPDATA%\WillowTools\Plugins</c>. Willow discovers the
/// type on the next start and lists it on the Widgets page.
/// </summary>
public interface IWidgetPlugin
{
    /// <summary>Stable, unique identifier. Use lower-case letters and dashes.</summary>
    string Id { get; }

    /// <summary>Name shown on the Widgets page and in the widget title.</summary>
    string Name { get; }

    /// <summary>One-line description shown on the Widgets page.</summary>
    string Description { get; }

    /// <summary>Author shown alongside the description.</summary>
    string Author { get; }

    /// <summary>Preferred width in device-independent pixels.</summary>
    double DefaultWidth { get; }

    /// <summary>Preferred height in device-independent pixels.</summary>
    double DefaultHeight { get; }

    /// <summary>
    /// Builds the widget content. Called on the UI thread whenever the widget
    /// is opened. The element is hosted inside a rounded, translucent Willow
    /// frame, so plugins should keep their own background transparent or very
    /// subtle. Returning an <see cref="IDisposable"/> is optional; Willow
    /// disposes it when the widget closes.
    /// </summary>
    /// <param name="context">Per-instance configuration and identifiers.</param>
    FrameworkElement CreateView(WidgetPluginContext context);
}

/// <summary>
/// Per-instance data passed to a plugin when its view is created.
/// </summary>
public sealed class WidgetPluginContext
{
    /// <summary>The widget instance id, for example <c>plugin-orbit</c>.</summary>
    public required string WidgetId { get; init; }

    /// <summary>
    /// Saved configuration, merged from the widget definition and any profile
    /// that was applied. Never null.
    /// </summary>
    public IReadOnlyDictionary<string, string> Config { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Optional callback a plugin can call to persist a new configuration
    /// dictionary. The host stores it in the widget layout and profiles.
    /// </summary>
    public Action<IReadOnlyDictionary<string, string>>? UpdateConfig { get; init; }

    /// <summary>Returns a configuration value or a fallback.</summary>
    public string GetConfig(string key, string fallback = "")
    {
        return Config.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : fallback;
    }
}
