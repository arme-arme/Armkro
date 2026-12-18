namespace Armchro.Core.Privacy;

/// <summary>
/// Decides whether a downloaded filter list may replace the cached (last known-good) copy. A captive portal,
/// an error page, a truncated transfer or a damaged file must never silently weaken or break blocking.
/// </summary>
public static class FilterListValidation
{
    /// <summary>A list that suddenly has less than this share of its previous rules is treated as truncated.</summary>
    public const double MinimumShareOfPreviousRules = 0.3;

    /// <summary>At least this share of the non-comment lines must be rules the engine understands.</summary>
    public const double MinimumRuleShare = 0.2;

    public sealed record Verdict(bool Accepted, string? Error, int Rules);

    public static Verdict Check(string text, int previousRules)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new Verdict(false, "The downloaded list is empty.", 0);
        }

        var controls = text.Take(65536).Count(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t');
        if (controls > 16)
        {
            return new Verdict(false, "The server sent binary data instead of a filter list.", 0);
        }

        var firstLine = text.AsSpan().TrimStart();
        if (firstLine.Length > 0 && firstLine[0] == '<')
        {
            return new Verdict(false, "The server returned a web page instead of a filter list.", 0);
        }

        if (firstLine.Length > 0 && firstLine[0] == '{')
        {
            return new Verdict(false, "The server returned an error message instead of a filter list.", 0);
        }

        var lines = text.Split('\n');
        var candidates = lines.Count(l => l.Trim() is { Length: > 0 } t && t[0] is not '!' and not '#' and not '[' || l.TrimStart().StartsWith("##", StringComparison.Ordinal));
        var builder = new FilterEngineBuilder();
        var stats = builder.AddLines("validation", FilterCategory.Ads, lines.Select(l => l.TrimEnd('\r')));
        var rules = stats.NetworkRules + stats.CosmeticRules;
        if (rules == 0)
        {
            return new Verdict(false, "The downloaded list contains no usable rules.", 0);
        }

        if (candidates > 0 && rules < candidates * MinimumRuleShare)
        {
            return new Verdict(false, $"Only {rules} of {candidates} lines are filter rules; this does not look like a filter list.", rules);
        }

        if (previousRules >= 100 && rules < previousRules * MinimumShareOfPreviousRules)
        {
            return new Verdict(false, $"The download looks incomplete ({rules} rules instead of about {previousRules}); the previous copy stays in use.", rules);
        }

        return new Verdict(true, null, rules);
    }
}
