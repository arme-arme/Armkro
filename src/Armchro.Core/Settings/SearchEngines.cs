namespace Armchro.Core.Settings;

public sealed record SearchEngine(string Id, string Name, string QueryUrl, string? SuggestUrl, bool IsBuiltIn)
{
    public string BuildSearchUrl(string query)
        => QueryUrl.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);

    public string? BuildSuggestUrl(string query)
        => SuggestUrl?.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);
}

public static class SearchEngines
{
    public const string DefaultId = "google";

    /// <summary>Suggestion endpoints return the OpenSearch JSON format: ["query", ["s1", "s2", ...]].</summary>
    public static readonly IReadOnlyList<SearchEngine> BuiltIn = new[]
    {
        new SearchEngine("google", "Google", "https://www.google.com/search?q=%s",
            "https://suggestqueries.google.com/complete/search?client=firefox&q=%s", true),
        new SearchEngine("bing", "Bing", "https://www.bing.com/search?q=%s",
            "https://api.bing.com/osjson.aspx?query=%s", true),
        new SearchEngine("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q=%s",
            "https://duckduckgo.com/ac/?q=%s&type=list", true),
        new SearchEngine("brave", "Brave Search", "https://search.brave.com/search?q=%s",
            "https://search.brave.com/api/suggest?q=%s", true),
        new SearchEngine("ecosia", "Ecosia", "https://www.ecosia.org/search?q=%s", null, true),
        new SearchEngine("startpage", "Startpage", "https://www.startpage.com/do/search?q=%s", null, true),
        new SearchEngine("yahoo", "Yahoo", "https://search.yahoo.com/search?p=%s", null, true),
    };

    public static IEnumerable<SearchEngine> All(SearchSettings settings)
    {
        foreach (var engine in BuiltIn)
        {
            yield return engine;
        }

        foreach (var custom in settings.CustomEngines)
        {
            if (IsValidTemplate(custom.QueryUrl))
            {
                yield return new SearchEngine(custom.Id, custom.Name, custom.QueryUrl, null, false);
            }
        }
    }

    public static SearchEngine Resolve(SearchSettings settings)
        => All(settings).FirstOrDefault(e => e.Id == settings.EngineId) ?? BuiltIn[0];

    public static bool IsValidTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template) || !template.Contains("%s", StringComparison.Ordinal))
        {
            return false;
        }

        return Uri.TryCreate(template.Replace("%s", "test", StringComparison.Ordinal), UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }
}
