using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using Navigatueur.Core.Sites;

namespace Navigatueur.App.Services;

/// <summary>
/// Blocks navigation to known-active phishing domains, sourced from the
/// community-maintained Phishing.Database project (plain one-domain-per-line
/// feed, no API key needed). Same shape as <see cref="AdBlockService"/>:
/// ships a bundled snapshot for day-one protection, then refreshes from the
/// live feed in the background — phishing domains churn much faster than ad
/// domains (most get taken down within days), so this refreshes every 6
/// hours rather than once a day.
/// </summary>
public sealed class PhishingProtectionService
{
    private const string ListUrl =
        "https://raw.githubusercontent.com/mitchellkrogza/Phishing.Database/master/phishing-domains-ACTIVE.txt";

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);

    private static readonly string CacheDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Navigatueur", "Phishing");

    private static readonly string CacheFilePath = Path.Combine(CacheDirectory, "domains.txt");

    private static readonly string SnapshotFilePath = Path.Combine(
        AppContext.BaseDirectory, "Resources", "Phishing", "phishing-domains.txt");

    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _timer;

    /// <summary>
    /// Read in the background while the window builds (400 000 domains);
    /// whoever needs the list before it's there waits, so no page ever loads
    /// unchecked.
    /// </summary>
    private volatile Task<DomainSet> _phishingDomains = Task.Run(
        () => LoadFromDisk(CacheFilePath) ?? LoadFromDisk(SnapshotFilePath) ?? DomainSet.Empty);

    public PhishingProtectionService()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _timer.Tick += (_, _) => Task.Run(RefreshIfDueAsync);
        _timer.Start();

        _ = Task.Run(RefreshIfDueAsync);
    }

    public bool IsPhishing(string? host) => _phishingDomains.GetAwaiter().GetResult().Covers(host);

    private async Task RefreshIfDueAsync()
    {
        if (File.Exists(CacheFilePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFilePath) < RefreshInterval)
        {
            return;
        }

        byte[] list;
        try
        {
            list = await _httpClient.GetByteArrayAsync(ListUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Offline, or the feed is unreachable right now — keep using whatever is already loaded.
            return;
        }

        var domains = DomainSet.Parse(list);
        if (domains.Count == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(CacheDirectory);
            await File.WriteAllBytesAsync(CacheFilePath, list);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-fatal: the in-memory set below is still updated for this session.
        }

        _phishingDomains = Task.FromResult(domains);
    }

    private static DomainSet? LoadFromDisk(string path)
    {
        try
        {
            return File.Exists(path) ? DomainSet.Parse(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
