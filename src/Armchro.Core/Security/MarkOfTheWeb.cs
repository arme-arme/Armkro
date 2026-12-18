using Armchro.Core.Logging;

namespace Armchro.Core.Security;

/// <summary>
/// Adds the Windows "Mark of the Web" (Zone.Identifier stream) to downloaded files so Windows SmartScreen,
/// Office Protected View and other protections treat them as coming from the internet.
/// </summary>
public static class MarkOfTheWeb
{
    public static bool HasMark(string path)
    {
        try
        {
            return File.Exists(path + ":Zone.Identifier");
        }
        catch
        {
            return false;
        }
    }

    public static bool Apply(string path, string? sourceUrl, string? referrerUrl)
    {
        try
        {
            if (!File.Exists(path) || HasMark(path))
            {
                return false;
            }

            var lines = new List<string> { "[ZoneTransfer]", "ZoneId=3" };
            if (IsShareableUrl(referrerUrl))
            {
                lines.Add("ReferrerUrl=" + referrerUrl);
            }

            if (IsShareableUrl(sourceUrl))
            {
                lines.Add("HostUrl=" + sourceUrl);
            }

            File.WriteAllText(path + ":Zone.Identifier", string.Join("\r\n", lines) + "\r\n");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not apply Mark of the Web.", ex);
            return false;
        }
    }

    private static bool IsShareableUrl(string? url)
        => !string.IsNullOrEmpty(url) && url.Length < 2048 && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                                                                 || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
}
