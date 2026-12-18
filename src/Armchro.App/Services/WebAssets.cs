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
