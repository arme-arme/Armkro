namespace Armchro.Core.Privacy;

/// <summary>Kinds of request a network rule can apply to (Adblock Plus option names in comments).</summary>
[Flags]
public enum ResourceType
{
    None = 0,
    Document = 1 << 0,       // $document (top-level page)
    Subdocument = 1 << 1,    // $subdocument / $frame
    Stylesheet = 1 << 2,     // $stylesheet / $css
    Script = 1 << 3,         // $script
    Image = 1 << 4,          // $image
    Font = 1 << 5,           // $font
    Media = 1 << 6,          // $media
    XmlHttpRequest = 1 << 7, // $xmlhttprequest / $xhr (also fetch)
    WebSocket = 1 << 8,      // $websocket
    Ping = 1 << 9,           // $ping (beacons, CSP reports)
    Object = 1 << 10,        // $object
    Other = 1 << 11,         // $other

    AllSubresources = Subdocument | Stylesheet | Script | Image | Font | Media | XmlHttpRequest | WebSocket | Ping | Object | Other,
    All = AllSubresources | Document,
}

public enum FilterCategory : byte
{
    Ads = 0,
    Trackers = 1,
    Malicious = 2,
    Annoyances = 3,
    Custom = 4,
}

[Flags]
public enum CategoryMask
{
    None = 0,
    Ads = 1 << FilterCategory.Ads,
    Trackers = 1 << FilterCategory.Trackers,
    Malicious = 1 << FilterCategory.Malicious,
    Annoyances = 1 << FilterCategory.Annoyances,
    Custom = 1 << FilterCategory.Custom,
    All = Ads | Trackers | Malicious | Annoyances | Custom,
}

/// <summary>Page-wide exceptions ($document, $elemhide, $generichide).</summary>
[Flags]
public enum PageExceptionFlags
{
    None = 0,
    Document = 1,
    ElemHide = 2,
    GenericHide = 4,
}

public static class FilterCategoryExtensions
{
    public static CategoryMask ToMask(this FilterCategory category) => (CategoryMask)(1 << (int)category);

    public static string DisplayName(this FilterCategory category) => category switch
    {
        FilterCategory.Ads => "Ads",
        FilterCategory.Trackers => "Trackers",
        FilterCategory.Malicious => "Malicious",
        FilterCategory.Annoyances => "Annoyances",
        FilterCategory.Custom => "Custom rules",
        _ => category.ToString(),
    };
}

/// <summary>Result of matching one request.</summary>
public readonly record struct BlockResult(bool Blocked, FilterCategory Category, string? Rule, int ListIndex)
{
    public static readonly BlockResult Allowed = new(false, FilterCategory.Ads, null, -1);
}

/// <summary>A filter list the browser can download and use.</summary>
public sealed class FilterListSubscription
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Download URL; null for lists compiled into the browser.</summary>
    public string? Url { get; set; }

    public string? HomepageUrl { get; set; }

    public FilterCategory Category { get; set; }

    public bool Enabled { get; set; } = true;

    public bool IsBuiltIn { get; set; }

    public bool IsUserAdded { get; set; }

    public DateTimeOffset? LastUpdated { get; set; }

    public int RuleCount { get; set; }

    public string? LastError { get; set; }

    public static List<FilterListSubscription> Defaults() => new()
    {
        new()
        {
            Id = "armchro-ads", Name = "Armchro essentials: ads (built-in)", Category = FilterCategory.Ads,
            IsBuiltIn = true, Enabled = true,
        },
        new()
        {
            Id = "armchro-trackers", Name = "Armchro essentials: trackers (built-in)", Category = FilterCategory.Trackers,
            IsBuiltIn = true, Enabled = true,
        },
        new()
        {
            Id = "easylist", Name = "EasyList", Category = FilterCategory.Ads, Enabled = true,
            Url = "https://easylist.to/easylist/easylist.txt", HomepageUrl = "https://easylist.to/",
        },
        new()
        {
            Id = "easyprivacy", Name = "EasyPrivacy", Category = FilterCategory.Trackers, Enabled = true,
            Url = "https://easylist.to/easylist/easyprivacy.txt", HomepageUrl = "https://easylist.to/",
        },
        new()
        {
            Id = "urlhaus", Name = "Malicious URL Blocklist (URLhaus)", Category = FilterCategory.Malicious, Enabled = true,
            Url = "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter.txt",
            HomepageUrl = "https://gitlab.com/malware-filter/urlhaus-filter",
        },
        new()
        {
            Id = "phishing", Name = "Phishing URL Blocklist", Category = FilterCategory.Malicious, Enabled = true,
            Url = "https://malware-filter.gitlab.io/malware-filter/phishing-filter.txt",
            HomepageUrl = "https://gitlab.com/malware-filter/phishing-filter",
        },
        new()
        {
            Id = "pgl", Name = "Peter Lowe's Ad and tracking server list", Category = FilterCategory.Ads, Enabled = false,
            Url = "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=adblockplus&showintro=0&mimetype=plaintext",
            HomepageUrl = "https://pgl.yoyo.org/adservers/",
        },
        new()
        {
            Id = "fanboy-annoyance", Name = "Fanboy's Annoyance List", Category = FilterCategory.Annoyances, Enabled = false,
            Url = "https://secure.fanboy.co.nz/fanboy-annoyance.txt", HomepageUrl = "https://www.fanboy.co.nz/",
        },
    };
}
