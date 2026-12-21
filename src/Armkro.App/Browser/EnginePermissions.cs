using Armkro.Core.Logging;
using Microsoft.Web.WebView2.Core;

namespace Armkro.App.Browser;

/// <summary>
/// Site permissions live in Armkro's own database only; every request is answered from there (PermissionRequested,
/// never saved in the engine). The engine's own saved states must stay Default: a state saved there is applied without
/// asking Armkro, so "Reset all permissions" would leave a site with the camera. Versions before 0.6.1 saved Allow and
/// Deny in the engine; those are cleared once per profile and session.
/// </summary>
internal static class EnginePermissions
{
    private static readonly HashSet<string> Cleaned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts every permission the engine has saved for this profile back to Default.</summary>
    public static async Task ResetAllAsync(CoreWebView2Profile profile)
    {
        try
        {
            var saved = await profile.GetNonDefaultPermissionSettingsAsync();
            foreach (var setting in saved)
            {
                await profile.SetPermissionStateAsync(setting.PermissionKind, setting.PermissionOrigin, CoreWebView2PermissionState.Default);
            }

            if (saved.Count > 0)
            {
                Log.Info($"Cleared {saved.Count} site permission(s) saved inside the browser engine.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("The browser engine's saved site permissions could not be cleared.", ex);
        }
    }

    /// <summary>Once per profile and session: clears states that older versions saved in the engine.</summary>
    public static void CleanOnce(CoreWebView2Profile profile)
    {
        string path;
        try
        {
            path = profile.ProfilePath + "|" + profile.IsInPrivateModeEnabled;
        }
        catch (Exception)
        {
            return;
        }

        lock (Cleaned)
        {
            if (!Cleaned.Add(path))
            {
                return;
            }
        }

        _ = ResetAllAsync(profile);
    }

    /// <summary>After a change in Armkro's database: the engine holds nothing of its own for this site.</summary>
    public static void Forget(CoreWebView2Profile profile, CoreWebView2PermissionKind kind, string origin)
    {
        try
        {
            _ = profile.SetPermissionStateAsync(kind, origin, CoreWebView2PermissionState.Default);
        }
        catch (Exception ex)
        {
            Log.Warn("A site permission could not be reset in the browser engine.", ex);
        }
    }
}
