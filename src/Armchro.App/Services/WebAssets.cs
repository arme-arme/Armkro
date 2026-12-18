using System.IO;
using System.Reflection;
using Armchro.Core.Logging;

namespace Armchro.App.Services;

/// <summary>
/// Internal pages (new tab page, dangerous-site warning) are embedded in the executable and copied
/// into each profile's Web folder, which WebView2 serves on a private virtual host. The host is not
/// reachable on the network and other sites cannot read from it.
/// </summary>
public static class WebAssets
{
    public const string Host = "app.armchro.internal";
    public const string Origin = "https://" + Host;
    public const string NewTabUrl = Origin + "/newtab.html";
    public const string ActionPrefix = Origin + "/action";

    public static bool IsInternal(string? url)
        => url != null && url.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase);

    public static bool IsNewTab(string? url)
        => url != null && url.StartsWith(NewTabUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsWarning(string? url)
        => url != null && url.StartsWith(Origin + "/warning.html", StringComparison.OrdinalIgnoreCase);

    public static bool IsAction(string? url)
        => url != null && url.StartsWith(ActionPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for any address on the internal host, whatever the scheme (the virtual host mapping also answers
    /// http://app.armchro.internal).
    /// </summary>
    public static bool IsInternalHost(string? url)
        => url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Equals(Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The internal page address with the tab's secret in the fragment ("#t=..."). The fragment is never sent to a
    /// server or in a Referer header, and other origins cannot read it, so only Armchro and the page itself know it.
    /// </summary>
    public static string WithToken(string url, string token)
    {
        if (!IsInternal(url) || IsAction(url))
        {
            return url;
        }

        var hash = url.IndexOf('#');
        return (hash < 0 ? url : url[..hash]) + "#t=" + token;
    }

    /// <summary>The secret an internal page was opened with ("#t=..."), or null.</summary>
    public static string? PageToken(string? url)
    {
        var hash = url?.IndexOf('#') ?? -1;
        return hash < 0 ? null : ReadParameter(url![(hash + 1)..], "t");
    }

    /// <summary>The secret an action carries ("?...&amp;t=..."), or null.</summary>
    public static string? ActionToken(string? url)
    {
        var q = url?.IndexOf('?') ?? -1;
        if (q < 0)
        {
            return null;
        }

        var hash = url!.IndexOf('#', q);
        return ReadParameter(hash < 0 ? url[(q + 1)..] : url[(q + 1)..hash], "t");
    }

    private static string? ReadParameter(string query, string name)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0 && pair.AsSpan(0, eq).SequenceEqual(name))
            {
                return Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }

        return null;
    }

    /// <summary>Constant-time comparison of two tokens (null never matches).</summary>
    public static bool TokenMatches(string? candidate, string expected)
        => candidate != null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(candidate), System.Text.Encoding.ASCII.GetBytes(expected));

    public static string WarningUrl(string blockedUrl, string reason, string listName)
        => $"{Origin}/warning.html?url={Uri.EscapeDataString(blockedUrl)}&reason={Uri.EscapeDataString(reason)}&list={Uri.EscapeDataString(listName)}";

    /// <summary>What the address bar shows for internal pages.</summary>
    public static string DisplayUrl(string? url)
    {
        if (url is null)
        {
            return string.Empty;
        }

        if (IsNewTab(url))
        {
            return string.Empty;
        }

        if (IsWarning(url))
        {
            return "armchro://warning";
        }

        return url;
    }

    public static void Extract(string directory)
    {
        Directory.CreateDirectory(directory);
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith("web.", StringComparison.Ordinal))
            {
                continue;
            }

            var fileName = name["web.".Length..];
            var target = Path.Combine(directory, fileName);
            try
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                var bytes = memory.ToArray();
                if (File.Exists(target) && new FileInfo(target).Length == bytes.Length && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
                {
                    continue;
                }

                File.WriteAllBytes(target, bytes);
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not extract internal page '{fileName}'.", ex);
            }
        }
    }
}
