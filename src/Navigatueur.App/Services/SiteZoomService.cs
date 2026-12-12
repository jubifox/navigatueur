using System.Windows.Threading;
using Navigatueur.Core.Settings;
using Navigatueur.Core.Sites;

namespace Navigatueur.App.Services;

/// <summary>
/// The zoom of each site, remembered from one visit to the next. Tabs tell it
/// what the user chose (wheel, keyboard, menu) and ask it what to apply when
/// they reach a site (see BrowserTabViewModel.ApplySiteZoom).
///
/// Like the forced dark mode's, a zoom chosen in a private window is only
/// remembered for this session: settings.json would otherwise keep a list of
/// the sites visited there.
/// </summary>
public sealed class SiteZoomService
{
    private readonly AppSettings _settings;
    private readonly Dictionary<string, double> _privateSites = new();

    /// <summary>One turn of the wheel goes through several steps: written once it has settled. Closing the window saves the settings anyway.</summary>
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public SiteZoomService(AppSettings settings)
    {
        _settings = settings;
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            AppServices.Settings.Save(_settings);
        };
    }

    /// <summary>Raised with the site whose zoom changed (its other tabs follow), or null when every site went back to normal.</summary>
    public event Action<string?>? Changed;

    /// <summary>How many sites have a zoom of their own (shown in Settings, with a reset button).</summary>
    public int SiteCount => _settings.SiteZooms.Count;

    public double FactorFor(string? url, bool isPrivate)
    {
        var saved = SiteZoomRules.FactorFor(url, _settings.SiteZooms);
        return isPrivate ? SiteZoomRules.FactorFor(url, _privateSites, saved) : saved;
    }

    public void SetForSite(string? url, double factor, bool isPrivate)
    {
        var changed = isPrivate
            ? SiteZoomRules.SetForSite(url, factor, _privateSites, SiteZoomRules.FactorFor(url, _settings.SiteZooms))
            : SiteZoomRules.SetForSite(url, factor, _settings.SiteZooms);
        if (!changed)
        {
            return;
        }

        if (!isPrivate)
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        Changed?.Invoke(SiteZoomRules.SiteKey(url));
    }

    public void Clear()
    {
        _settings.SiteZooms.Clear();
        _privateSites.Clear();
        _saveTimer.Stop();
        AppServices.Settings.Save(_settings);
        Changed?.Invoke(null);
    }
}
