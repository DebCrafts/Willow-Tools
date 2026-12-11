using System.Diagnostics;
using Microsoft.Win32;
using WillowTools.Common;

namespace WillowTools.Core.Shell;

/// <summary>
/// Keeps the Windows "Run at login" entry in sync with the user's setting.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Willow Tools";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (key == null)
            {
                return;
            }

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            var ui = AppPaths.FindProjectExecutable("WillowTools.UI.WinUI", "WILLOWTOOLS_UI_PATH");
            var core = AppPaths.FindProjectExecutable("WillowTools.Core", "WILLOWTOOLS_CORE_PATH");
            var target = ui ?? core;
            if (string.IsNullOrWhiteSpace(target))
            {
                return;
            }

            key.SetValue(ValueName, $"\"{target}\" --background");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not update startup registration: {ex.Message}");
        }
    }
}
