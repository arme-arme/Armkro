namespace Armkro.Core.Navigation;

/// <summary>
/// Addresses saved by versions from before the rename (Armchro, 0.5.2 and older): internal pages on
/// app.armchro.internal and armchro:// shortcuts. They are read as the same pages under the new name.
/// </summary>
public static class LegacyNames
{
    private const string OldScheme = "armchro:";
    private const string NewScheme = "armkro:";
    private const string OldHost = "app.armchro.internal";
    private const string NewHost = "app.armkro.internal";

    public static string UpgradeUrl(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        if (url.StartsWith(OldScheme, StringComparison.OrdinalIgnoreCase))
        {
            return NewScheme + url[OldScheme.Length..];
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.Host.Equals(OldHost, StringComparison.OrdinalIgnoreCase))
        {
            var start = url.IndexOf(OldHost, StringComparison.OrdinalIgnoreCase);
            return url[..start] + NewHost + url[(start + OldHost.Length)..];
        }

        return url;
    }
}
