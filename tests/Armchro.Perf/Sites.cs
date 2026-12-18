using System.Text;
using Armchro.E2E.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Armchro.Perf;

/// <summary>
/// Synthetic but realistic web sites served locally, so every run (and every Armchro version) sees exactly the same
/// pages: a news-style page with ~60 image cards, a script-built 1,500-row table, a live ticker (1 s timer), an
/// event-loop lag probe, and requests to ad and tracker hosts that Armchro's built-in lists block (so nothing ever
/// leaves the PC). Each site uses its own host name (siteN.localhost), so it gets its own renderer like a real site.
/// </summary>
public static class Sites
{
    public static void Register(TestServer server)
    {
        server.Handle("/site", context => Html(context, SitePage(Int(context, "i"), Int(context, "p"))));
        server.Handle("/app.js", context =>
        {
            context.Response.ContentType = "text/javascript";
            return context.Response.WriteAsync(AppScript);
        });
        server.Handle("/img", context =>
        {
            context.Response.ContentType = "image/svg+xml";
            var n = Int(context, "n");
            var hue = (n * 47) % 360;
            return context.Response.WriteAsync(
                $"<svg xmlns='http://www.w3.org/2000/svg' width='320' height='180'><rect width='320' height='180' fill='hsl({hue},55%,55%)'/>" +
                $"<circle cx='{60 + n % 200}' cy='90' r='50' fill='hsl({(hue + 120) % 360},60%,70%)'/><text x='16' y='160' font-size='22' fill='#fff'>Image {n}</text></svg>");
        });
        server.Handle("/anim", context => Html(context, AnimationPage));
        server.Handle("/big", async context =>
        {
            // A large download at ~20 MB/s, so it takes long enough to measure the interface's CPU while it runs.
            var mb = Math.Max(1, Int(context, "mb"));
            context.Response.ContentType = "application/octet-stream";
            context.Response.Headers.ContentDisposition = "attachment; filename=\"perf-download.bin\"";
            context.Response.ContentLength = mb * 1048576L;
            var chunk = new byte[1048576];
            new Random(1).NextBytes(chunk);
            for (var i = 0; i < mb; i++)
            {
                await context.Response.Body.WriteAsync(chunk);
                await Task.Delay(50);
            }
        });
    }

    public static string SiteUrl(TestServer server, int site, int page = 0) => server.Url($"site{site}.localhost", $"/site?i={site}&p={page}");

    public static string AnimationUrl(TestServer server) => server.Url("anim.localhost", "/anim");

    private static int Int(HttpContext context, string name) => int.TryParse(context.Request.Query[name], out var v) ? v : 0;

    private static Task Html(HttpContext context, string html)
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync(html);
    }

    private static string SitePage(int site, int page)
    {
        var sb = new StringBuilder(160_000);
        sb.Append("<!doctype html><html><head><meta charset='utf-8'><title>Site ").Append(site).Append(" page ").Append(page).Append("</title><style>")
          .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:0;background:#fafafa;color:#222}header{background:#123;color:#fff;padding:16px 24px;position:sticky;top:0}")
          .Append("nav a{color:#9cf;margin-right:12px}main{display:grid;grid-template-columns:repeat(auto-fill,minmax(320px,1fr));gap:16px;padding:24px}")
          .Append(".card{background:#fff;border-radius:8px;box-shadow:0 1px 4px rgba(0,0,0,.15);overflow:hidden;transition:transform .2s}.card:hover{transform:scale(1.02)}")
          .Append(".card img{width:100%;height:180px;display:block}.card p{padding:0 14px 14px;line-height:1.5}table{border-collapse:collapse;margin:24px}td{border:1px solid #ddd;padding:2px 6px}")
          .Append("#ticker{font-weight:600}.ad{min-height:90px;background:#eee}</style>")
          .Append("<script src='https://www.google-analytics.com/analytics.js' async></script>")
          .Append("<script src='https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js' async></script>")
          .Append("</head><body><header><b>Site ").Append(site).Append("</b> <span id='ticker'>live</span><nav>");
        for (var i = 0; i < 30; i++)
        {
            sb.Append("<a href='/site?i=").Append(site).Append("&p=").Append(i).Append("'>Section ").Append(i).Append("</a>");
        }

        sb.Append("</nav></header><div class='ad'><img src='https://ad.doubleclick.net/ddm/ad/").Append(site).Append("x").Append(page).Append(".gif' width='728' height='90'>")
          .Append("<iframe src='https://googleads.g.doubleclick.net/pagead/ads?site=").Append(site).Append("' width='300' height='90'></iframe></div><main>");
        for (var c = 0; c < 60; c++)
        {
            var n = site * 1000 + page * 100 + c;
            sb.Append("<article class='card'><img loading='lazy' src='/img?n=").Append(n).Append("' alt=''><h3 style='padding:0 14px'>Story ").Append(n).Append("</h3><p>");
            for (var w = 0; w < 6; w++)
            {
                sb.Append("Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. ");
            }

            sb.Append("</p></article>");
        }

        sb.Append("</main><table id='data'></table><footer style='padding:24px'>Footer of site ").Append(site).Append("</footer>")
          .Append("<script src='/app.js'></script></body></html>");
        return sb.ToString();
    }

    private const string AppScript = """
        (function () {
          // Script-built table (like a data grid or comment list).
          var table = document.getElementById('data');
          var html = '';
          for (var r = 0; r < 1500; r++) {
            html += '<tr><td>' + r + '</td><td>row ' + (r * 7919 % 1000) + '</td><td>' + (r % 13 ? 'ok' : 'warn') + '</td></tr>';
          }
          table.innerHTML = html;
          table.addEventListener('click', function (e) { e.target.style.background = '#ffd'; });
          // Live ticker (1 s timer), like news, prices or a chat badge.
          var n = 0;
          setInterval(function () { document.getElementById('ticker').textContent = 'live ' + (++n); }, 1000);
          // Tracker beacon every 10 s (blocked by Armchro's built-in lists).
          setInterval(function () { fetch('https://www.google-analytics.com/collect?v=1&t=' + Date.now(), { mode: 'no-cors' }).catch(function () {}); }, 10000);
          // Event-loop lag probe read by the benchmark (largest delay of a 100 ms timer since the last reset).
          window.__maxLag = 0;
          var last = performance.now();
          setInterval(function () {
            var now = performance.now();
            window.__maxLag = Math.max(window.__maxLag, now - last - 100);
            last = now;
          }, 100);
        })();
        """;

    private const string AnimationPage = """
        <!doctype html><html><head><meta charset="utf-8"><title>Animation</title><style>
        .b{width:40px;height:40px;margin:4px;display:inline-block;background:#48f;animation:spin 1s linear infinite}
        @keyframes spin{from{transform:rotate(0)}to{transform:rotate(360deg)}}</style></head><body>
        <canvas id="c" width="600" height="300"></canvas><div id="boxes"></div><script>
        for (var i = 0; i < 60; i++) { var d = document.createElement('div'); d.className = 'b'; document.getElementById('boxes').appendChild(d); }
        var ctx = document.getElementById('c').getContext('2d'), t = 0;
        (function frame() { t++; ctx.fillStyle = 'hsl(' + (t % 360) + ',60%,50%)'; ctx.fillRect(0, 0, 600, 300);
          for (var k = 0; k < 200; k++) { ctx.fillStyle = 'rgba(255,255,255,0.3)'; ctx.fillRect((t * 3 + k * 37) % 600, (k * 53) % 300, 8, 8); }
          requestAnimationFrame(frame); })();
        </script></body></html>
        """;
}
