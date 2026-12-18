using System.Net;

namespace Armchro.Core.Net;

/// <summary>
/// HTTP clients for Armchro's own requests (search suggestions, filter-list downloads). They never store or
/// send cookies, so a server cannot use them to recognise the user. Callers create one client per profile
/// (separate connection pool) so requests from different profiles never share a connection either.
/// </summary>
public static class PrivateHttp
{
    public static HttpClient Create(TimeSpan timeout, string userAgent = "ArmchroBrowser")
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }
}
