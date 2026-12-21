using System.Net;
using System.Text;
using Armkro.Core.Settings;

namespace Armkro.Mobile;

/// <summary>Armkro's own pages: the new tab page and the dangerous-site warning. Plain HTML without scripts.</summary>
public static class Pages
{
    public const string NewTabUrl = "armkro://newtab/";
    public const string FocusAddressUrl = "armkro://focus-address";
    public const string BackUrl = "armkro://back";
    public const string ContinuePrefix = "armkro://continue";

    public sealed record Tile(string Title, string Url);

    public static string NewTab(ThemeStyle style, SearchEngine engine, IReadOnlyList<Tile> tiles)
    {
        var t = style.Theme;
        var sb = new StringBuilder(4096);
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
          .Append("<title>New tab</title><style>")
          .Append(":root{color-scheme:").Append(t.IsDark ? "dark" : "light").Append(";}")
          .Append("body{margin:0;min-height:100vh;font-family:system-ui,sans-serif;background:").Append(ThemeStyle.Css(t.PageBackground))
          .Append(";color:").Append(ThemeStyle.Css(t.Text)).Append(";}");
        if (style.HasGradient)
        {
            sb.Append("body{background:linear-gradient(160deg,").Append(ThemeStyle.Css(t.Frame)).Append(',')
              .Append(ThemeStyle.Css(t.FrameGradient)).Append(");}");
        }

        var glow = t.Glow ? $"box-shadow:0 0 14px {ThemeStyle.Css(t.Accent)};" : string.Empty;
        sb.Append(".wrap{max-width:640px;margin:0 auto;padding:12vh 18px 32px;}")
          .Append("h1{font-size:30px;font-weight:600;text-align:center;margin:0 0 22px;letter-spacing:.5px;color:")
          .Append(ThemeStyle.Css(t.Glow ? t.Accent : t.Text)).Append(';')
          .Append(t.Glow ? $"text-shadow:0 0 12px {ThemeStyle.Css(t.Accent)};" : string.Empty).Append('}')
          .Append(".search{display:block;padding:14px 18px;border-radius:26px;text-decoration:none;font-size:16px;background:")
          .Append(ThemeStyle.Css(t.Surface)).Append(";color:").Append(ThemeStyle.Css(t.TextMuted)).Append(";border:1px solid ")
          .Append(ThemeStyle.Css(t.Glow ? t.Accent : t.Border)).Append(';').Append(glow).Append('}')
          .Append(".tiles{display:grid;grid-template-columns:repeat(4,1fr);gap:14px 8px;margin-top:34px;}")
          .Append(".tile{display:flex;flex-direction:column;align-items:center;text-decoration:none;color:").Append(ThemeStyle.Css(t.Text)).Append(";min-width:0;}")
          .Append(".icon{width:48px;height:48px;border-radius:").Append(t.Corners == Armkro.Core.Themes.CornerStyle.Square ? "6px" : "50%")
          .Append(";display:flex;align-items:center;justify-content:center;font-size:20px;font-weight:600;background:")
          .Append(ThemeStyle.Css(t.SurfaceAlt)).Append(";color:").Append(ThemeStyle.Css(t.Accent)).Append(";border:1px solid ")
          .Append(ThemeStyle.Css(t.Border)).Append(";}")
          .Append(".name{font-size:12px;margin-top:6px;max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:")
          .Append(ThemeStyle.Css(t.TextMuted)).Append(";}")
          .Append("</style></head><body><div class=\"wrap\"><h1>Armkro</h1>")
          .Append("<a class=\"search\" href=\"").Append(FocusAddressUrl).Append("\">Search ")
          .Append(WebUtility.HtmlEncode(engine.Name)).Append(" or type an address</a>");

        if (tiles.Count > 0)
        {
            sb.Append("<div class=\"tiles\">");
            foreach (var tile in tiles)
            {
                var title = string.IsNullOrWhiteSpace(tile.Title) ? (Armkro.Core.Navigation.DomainUtils.GetHost(tile.Url) ?? tile.Url) : tile.Title;
                var letter = LetterFor(tile.Url, title);
                sb.Append("<a class=\"tile\" href=\"").Append(WebUtility.HtmlEncode(tile.Url)).Append("\"><span class=\"icon\">")
                  .Append(WebUtility.HtmlEncode(letter)).Append("</span><span class=\"name\">")
                  .Append(WebUtility.HtmlEncode(title)).Append("</span></a>");
            }

            sb.Append("</div>");
        }

        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    public static string DangerousSite(ThemeStyle style, string url, string listName, string continueUrl)
    {
        var t = style.Theme;
        var host = Armkro.Core.Navigation.DomainUtils.GetHost(url) ?? "This site";
        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
               + "<title>Dangerous site blocked</title><style>"
               + "body{margin:0;font-family:system-ui,sans-serif;background:" + ThemeStyle.Css(t.PageBackground) + ";color:" + ThemeStyle.Css(t.Text) + ";}"
               + ".wrap{max-width:560px;margin:0 auto;padding:10vh 22px;}h1{color:" + ThemeStyle.Css(t.Danger) + ";font-size:24px;}"
               + "p{line-height:1.5;color:" + ThemeStyle.Css(t.TextMuted) + ";}b{color:" + ThemeStyle.Css(t.Text) + ";word-break:break-all;}"
               + ".back{display:inline-block;margin-top:18px;padding:12px 22px;border-radius:22px;text-decoration:none;background:"
               + ThemeStyle.Css(t.Accent) + ";color:" + ThemeStyle.Css(t.AccentText) + ";font-weight:600;}"
               + ".go{display:block;margin-top:34px;font-size:13px;color:" + ThemeStyle.Css(t.TextMuted) + ";}"
               + "</style></head><body><div class=\"wrap\"><h1>Dangerous site blocked</h1>"
               + "<p><b>" + WebUtility.HtmlEncode(host) + "</b> is on the list <b>" + WebUtility.HtmlEncode(listName)
               + "</b> of sites that spread malware or try to steal passwords. Armkro stopped it before it loaded.</p>"
               + "<p>Lists can be wrong, but unless you are sure the site is safe, go back.</p>"
               + "<a class=\"back\" href=\"" + BackUrl + "\">Go back</a>"
               + "<a class=\"go\" href=\"" + WebUtility.HtmlEncode(continueUrl) + "\">Continue to the site anyway (not recommended)</a>"
               + "</div></body></html>";
    }

    public static string BuildContinueUrl(string token, string url)
        => ContinuePrefix + "?token=" + Uri.EscapeDataString(token) + "&url=" + Uri.EscapeDataString(url);

    /// <summary>Reads a continue link; null unless <paramref name="redeem"/> accepts its token for its address.</summary>
    public static string? ParseContinueUrl(string link, Func<string, string, bool> redeem)
    {
        var query = link.IndexOf('?', StringComparison.Ordinal) is var q and >= 0 ? link[(q + 1)..] : string.Empty;
        string? foundToken = null;
        string? url = null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            var value = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : string.Empty;
            if (kv[0] == "token")
            {
                foundToken = value;
            }
            else if (kv[0] == "url")
            {
                url = value;
            }
        }

        return foundToken is not null && MobileServices.IsWebUrl(url) && redeem(foundToken, url!) ? url : null;
    }

    private static string LetterFor(string url, string title)
    {
        var host = Armkro.Core.Navigation.DomainUtils.GetHost(url);
        if (host is not null)
        {
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                host = host[4..];
            }

            if (host.Length > 0 && char.IsLetterOrDigit(host[0]))
            {
                return char.ToUpperInvariant(host[0]).ToString();
            }
        }

        return title.Length > 0 ? char.ToUpperInvariant(title[0]).ToString() : "•";
    }
}
