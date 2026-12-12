using Navigatueur.Core.Settings;
using Navigatueur.Core.Shortcuts;
using Navigatueur.Core.Sites;
using Xunit;

namespace Navigatueur.Core.Tests;

public class SiteZoomRulesTests
{
    [Fact]
    public void AZoom_BelongsToItsHost_WwwAside()
    {
        var sites = new Dictionary<string, double>();

        Assert.True(SiteZoomRules.SetForSite("https://www.example.com/page", 1.25, sites));

        Assert.Equal(new Dictionary<string, double> { ["example.com"] = 1.25 }, sites);
        Assert.Equal(1.25, SiteZoomRules.FactorFor("http://example.com/other", sites));
        Assert.Equal(1, SiteZoomRules.FactorFor("https://docs.example.com/", sites));
        Assert.Equal(1, SiteZoomRules.FactorFor("https://example.org/", sites));
    }

    [Fact]
    public void BackToTheNormalSize_TheSiteIsForgotten()
    {
        var sites = new Dictionary<string, double> { ["example.com"] = 1.5 };

        Assert.True(SiteZoomRules.SetForSite("https://example.com/", 1, sites));
        Assert.Empty(sites);
        Assert.False(SiteZoomRules.SetForSite("https://example.com/", 1, sites));
    }

    [Fact]
    public void SetForSite_SaysWhenNothingChanged_EngineRoundingIncluded()
    {
        var sites = new Dictionary<string, double> { ["example.com"] = 1.1 };

        Assert.False(SiteZoomRules.SetForSite("https://example.com/", 1.100000023841858, sites));
        Assert.Equal(1.1, sites["example.com"]);
    }

    [Theory]
    [InlineData(InternalPages.SettingsUrl)]
    [InlineData("about:blank")]
    [InlineData("file:///C:/page.html")]
    [InlineData(null)]
    public void PagesThatAreNotASite_AreNotRemembered(string? url)
    {
        var sites = new Dictionary<string, double>();

        Assert.False(SiteZoomRules.SetForSite(url, 2, sites));
        Assert.Empty(sites);
        Assert.Equal(1, SiteZoomRules.FactorFor(url, sites));
    }

    [Fact]
    public void InAPrivateWindow_TheSavedZoomIsTheFallback_AndNormalSizeIsAChoice()
    {
        var saved = 1.5;
        var privateSites = new Dictionary<string, double>();

        Assert.Equal(1.5, SiteZoomRules.FactorFor("https://example.com/", privateSites, saved));

        SiteZoomRules.SetForSite("https://example.com/", 1, privateSites, saved);
        Assert.Equal(1, SiteZoomRules.FactorFor("https://example.com/", privateSites, saved));

        SiteZoomRules.SetForSite("https://example.com/", 1.5, privateSites, saved);
        Assert.Empty(privateSites);
    }

    [Theory]
    [InlineData(1, true, 1.1)]
    [InlineData(1, false, 0.9)]
    [InlineData(1.1, true, 1.25)]
    [InlineData(1.3, true, 1.5)]
    [InlineData(1.3, false, 1.25)]
    [InlineData(5, true, 5)]
    [InlineData(0.25, false, 0.25)]
    public void Next_FollowsTheEngineSteps(double current, bool larger, double expected) =>
        Assert.Equal(expected, SiteZoomRules.Next(current, larger));

    [Fact]
    public void Settings_RepairTheirZooms()
    {
        var settings = AppSettingsSerializer.Deserialize(
            "{\"SiteZooms\":{\"a.fr\":1.25,\"b.fr\":1,\"c.fr\":90,\" \":2}}");

        Assert.Equal(new Dictionary<string, double> { ["a.fr"] = 1.25, ["c.fr"] = 5 }, settings.SiteZooms);
        Assert.Empty(AppSettingsSerializer.Deserialize("{\"SiteZooms\":null}").SiteZooms);
        Assert.Equal(1.25, AppSettingsSerializer.Deserialize(AppSettingsSerializer.Serialize(settings)).SiteZooms["a.fr"]);
    }

    [Theory]
    [InlineData("Ctrl+0", ShortcutCommands.ZoomReset)]
    [InlineData("Ctrl+Plus", ShortcutCommands.ZoomIn)]
    [InlineData("Ctrl+Shift+Plus", ShortcutCommands.ZoomIn)]
    [InlineData("Ctrl+Minus", ShortcutCommands.ZoomOut)]
    public void ZoomKeys_AreNavigatueurs(string gesture, string command)
    {
        Assert.True(ShortcutMap.Build(null).TryGetCommand(ShortcutGesture.Parse(gesture), out var id));
        Assert.Equal(command, id);
    }
}
