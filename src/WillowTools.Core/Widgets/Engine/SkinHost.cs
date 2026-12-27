namespace WillowTools.Core.Widgets.Engine;

/// <summary>
/// Pointer information captured for a mouse-triggered action. Used for the
/// Rainmeter $MouseX$ / $MouseY$ event variables.
/// </summary>
public sealed class MouseEventInfo
{
    public double ScreenX { get; init; }

    public double ScreenY { get; init; }

    public double LocalX { get; init; }

    public double LocalY { get; init; }

    public double TargetX { get; init; }

    public double TargetY { get; init; }

    public double TargetWidth { get; init; }

    public double TargetHeight { get; init; }
}

/// <summary>
/// Window-side services required by a running skin. Implemented by the
/// layered widget window that hosts the skin.
/// </summary>
public interface ISkinHost
{
    double WindowWidth { get; }

    double WindowHeight { get; }

    void ShowSkin(bool fade);

    void HideSkin(bool fade);

    void ToggleSkin(bool fade);

    void RefreshSkin();

    void RefreshAllSkins();

    void UnloadSkin();

    void NotifySkinSizeChanged();

    void MoveWindow(double x, double y);

    void SetZPosition(int zPosition);

    void SetClickThrough(bool value);

    bool GetClickThrough();

    void SetDraggable(bool value);

    bool GetDraggable();

    void SetSnapEdges(bool value);

    bool GetSnapEdges();

    void SetKeepOnScreen(bool value);

    bool GetKeepOnScreen();

    void SetSavePosition(bool value);

    void SetAlphaValue(int alpha);

    void SetFadeDuration(int milliseconds);

    void SetUpdateInterval(int milliseconds);

    void ActivateConfig(string config, string file);

    void DeactivateConfig(string config, string file);

    void ToggleConfig(string config, string file);

    void OpenWidgetsManager();

    void WriteClipboard(string text);

    void FocusSkin();
}
