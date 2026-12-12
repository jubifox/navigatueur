namespace Navigatueur.Core.Sites;

/// <summary>
/// The zoom each site was left at. Like in other browsers a zoom belongs to
/// one exact host ("www." aside): zooming google.com leaves docs.google.com
/// alone. Only sites that differ from the normal size are kept.
/// </summary>
public static class SiteZoomRules
{
    public const double Normal = 1.0;

    /// <summary>Chromium's own steps, the ones Ctrl + wheel goes through: the menu and the keyboard follow the same.</summary>
    private static readonly double[] Steps =
    {
        0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5,
    };

    /// <summary>The host a zoom is stored under, or null for a page whose zoom isn't remembered (internal page, about:blank, file…).</summary>
    public static string? SiteKey(string? url) => ForceDarkRules.SiteKey(url);

    /// <summary>The next step up or down from <paramref name="current"/>, or the last one when there is none left.</summary>
    public static double Next(double current, bool larger)
    {
        const double tolerance = 0.005;
        return larger
            ? Steps.Where(step => step > current + tolerance).DefaultIfEmpty(Steps[^1]).First()
            : Steps.Where(step => step < current - tolerance).DefaultIfEmpty(Steps[0]).Last();
    }

    /// <summary>What's stored and shown: a percentage without the engine's rounding noise (1.10000002), within its limits.</summary>
    public static double Clean(double factor) =>
        double.IsFinite(factor) ? Math.Round(Math.Clamp(factor, Steps[0], Steps[^1]), 2) : Normal;

    /// <param name="fallback">For a site without an entry: the normal size, or what another list says (private windows).</param>
    public static double FactorFor(string? url, IReadOnlyDictionary<string, double> sites, double fallback = Normal) =>
        SiteKey(url) is { } key && sites.TryGetValue(key, out var factor) ? factor : fallback;

    /// <summary>Remembers the zoom of <paramref name="url"/>'s site. Back to <paramref name="fallback"/>, its entry goes away. Returns false when nothing changed.</summary>
    public static bool SetForSite(string? url, double factor, IDictionary<string, double> sites, double fallback = Normal)
    {
        if (SiteKey(url) is not { } key)
        {
            return false;
        }

        factor = Clean(factor);
        if (factor == fallback)
        {
            return sites.Remove(key);
        }

        if (sites.TryGetValue(key, out var known) && known == factor)
        {
            return false;
        }

        sites[key] = factor;
        return true;
    }

    /// <summary>Drops what a hand-edited file could hold that means nothing: blank hosts, the normal size; brings the rest within limits.</summary>
    public static void Repair(IDictionary<string, double> sites)
    {
        foreach (var (key, factor) in sites.ToList())
        {
            var clean = Clean(factor);
            if (string.IsNullOrWhiteSpace(key) || clean == Normal)
            {
                sites.Remove(key);
            }
            else if (clean != factor)
            {
                sites[key] = clean;
            }
        }
    }
}
