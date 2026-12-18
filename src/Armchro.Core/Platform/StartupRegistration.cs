using Armchro.Core.Logging;
using Microsoft.Win32;

namespace Armchro.Core.Platform;

/// <summary>"Start Armchro when I sign in to Windows" (per-user Run key, no admin rights needed).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ArmchroBrowser";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled, string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                key.SetValue(ValueName, $"\"{executablePath}\" --startup");
            }
            else if (key.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not change the Windows startup entry.", ex);
            throw;
        }
    }
}
