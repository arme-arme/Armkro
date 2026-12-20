using Armkro.Core.Logging;
using Microsoft.Win32;

namespace Armkro.Core.Platform;

/// <summary>"Start Armkro when I sign in to Windows" (per-user Run key, no admin rights needed).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ArmkroBrowser";
    private const string LegacyValueName = "ArmchroBrowser";

    /// <summary>Moves an entry made before the rename (Armchro) to the new name and program. Returns true if one was found.</summary>
    public static bool MigrateLegacy(string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(LegacyValueName) is not string)
            {
                return false;
            }

            key.SetValue(ValueName, $"\"{executablePath}\" --startup");
            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not move the Windows startup entry to the new name.", ex);
            return false;
        }
    }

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
