namespace Armkro.Core.Privacy;

/// <summary>
/// Android WebView does not say what kind of resource a request is (WebView2 does), so the Android app guesses it from
/// the Accept header, the address and two ping headers. Requests that could be either a script or a fetch count as both.
/// </summary>
public static class RequestTypeGuess
{
    /// <summary>
    /// The kind of request. <paramref name="hasPingHeader"/>: the request carries <c>Ping-To</c> or <c>Ping-From</c>,
    /// which browsers send only with hyperlink-auditing pings (<c>&lt;a ping&gt;</c>).
    /// </summary>
    /// <remarks>
    /// "Ping" is never part of a guess. An address without a known file extension could be a script, a fetch, a beacon
    /// or a video segment; counting it as a ping made EasyPrivacy's <c>*$ping,third-party</c> block every such
    /// third-party request, YouTube's video data (googlevideo.com/videoplayback) included. Rules that name an address
    /// still block beacons, because they match the script/fetch/other part of the guess.
    /// </remarks>
    public static ResourceType Guess(string url, string? accept, bool hasPingHeader)
    {
        if (hasPingHeader)
        {
            return ResourceType.Ping;
        }

        if (accept is not null)
        {
            if (accept.StartsWith("text/css", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.Stylesheet;
            }

            if (accept.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.Image;
            }

            if (accept.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.Subdocument;
            }

            if (accept.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) || accept.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.XmlHttpRequest;
            }
        }

        if (url.StartsWith("ws", StringComparison.OrdinalIgnoreCase))
        {
            return ResourceType.WebSocket;
        }

        var path = PathOf(url);
        var dot = path.LastIndexOf('.');
        var ext = dot >= 0 && dot > path.LastIndexOf('/') ? path[(dot + 1)..].ToLowerInvariant() : string.Empty;
        return ext switch
        {
            "js" or "mjs" => ResourceType.Script,
            "css" => ResourceType.Stylesheet,
            "png" or "jpg" or "jpeg" or "gif" or "webp" or "svg" or "ico" or "avif" or "bmp" => ResourceType.Image,
            "woff" or "woff2" or "ttf" or "otf" or "eot" => ResourceType.Font,
            "mp4" or "webm" or "m3u8" or "mp3" or "m4a" or "ogg" or "ts" or "m4s" or "mpd" => ResourceType.Media,
            "html" or "htm" => ResourceType.Subdocument,
            _ => ResourceType.Script | ResourceType.XmlHttpRequest | ResourceType.Other,
        };
    }

    private static string PathOf(string url)
    {
        var start = url.IndexOf("://", StringComparison.Ordinal);
        start = start < 0 ? 0 : url.IndexOf('/', start + 3);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = url.IndexOfAny(['?', '#'], start);
        return end < 0 ? url[start..] : url[start..end];
    }
}
