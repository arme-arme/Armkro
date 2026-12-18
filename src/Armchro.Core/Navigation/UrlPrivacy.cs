namespace Armchro.Core.Navigation;

/// <summary>
/// Removes sign-in data from addresses before they are shown or stored. An address such as
/// <c>https://user:password@example.com/</c> carries a password in plain text; Armchro never writes it to
/// history, sessions, bookmarks, downloads, security events or logs, and never displays it.
/// </summary>
public static class UrlPrivacy
{
    /// <summary>
    /// Returns <paramref name="url"/> without the <c>user:password@</c> part of its authority. Anything that is
    /// not a hierarchical URL (data:, about:, javascript:, plain text) is returned unchanged.
    /// </summary>
    public static string StripCredentials(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return url;
        }

        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0 || !IsScheme(url.AsSpan(0, schemeEnd)))
        {
            return url;
        }

        var authorityStart = schemeEnd + 3;
        var authorityEnd = url.IndexOfAny(['/', '?', '#', '\\'], authorityStart);
        if (authorityEnd < 0)
        {
            authorityEnd = url.Length;
        }

        var at = url.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
        return at < 0 ? url : string.Concat(url.AsSpan(0, authorityStart), url.AsSpan(at + 1));
    }

    private static readonly System.Text.RegularExpressions.Regex CredentialsInText = new(
        @"\b([a-z][a-z0-9+.\-]*://)[^/?#\s@\\]*@",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    /// <summary>Removes <c>user:password@</c> from every address inside free text (titles, event details).</summary>
    public static string RedactText(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('@') || !text.Contains("://", StringComparison.Ordinal))
        {
            return text;
        }

        try
        {
            return CredentialsInText.Replace(text, "$1");
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return "(address removed)";
        }
    }

    /// <summary>Null-tolerant variant of <see cref="RedactText"/>.</summary>
    public static string? RedactTextOrNull(string? text) => text is null ? null : RedactText(text);

    /// <summary>Null-tolerant variant for optional fields.</summary>
    public static string? StripCredentialsOrNull(string? url) => url is null ? null : StripCredentials(url);

    /// <summary>True when the address contains a user name or password.</summary>
    public static bool HasCredentials(string? url) => url is not null && !ReferenceEquals(StripCredentials(url), url);

    private static bool IsScheme(ReadOnlySpan<char> s)
    {
        if (s.Length == 0 || !char.IsAsciiLetter(s[0]))
        {
            return false;
        }

        foreach (var c in s)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
            {
                return false;
            }
        }

        return true;
    }
}
