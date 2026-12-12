using Navigatueur.Core.Sites;
using Xunit;

namespace Navigatueur.Core.Tests;

public class PageRulesScriptTests
{
    [Fact]
    public void WithoutRules_ThereIsNoScript() =>
        Assert.Equal(string.Empty, PageRulesScript.Build(new Dictionary<string, List<string>>(), new Dictionary<string, List<string[]>>()));

    [Fact]
    public void Rules_AreWrittenAsOneTextLinePerSite()
    {
        var script = PageRulesScript.Build(
            new Dictionary<string, List<string>> { ["Example.com"] = new() { ".ad", "a[href=\"x\"]" }, ["b.fr"] = new() { "#pub" } },
            new Dictionary<string, List<string[]>> { ["b.fr"] = new() { new[] { "a.b", "undefined" } } });

        Assert.Contains(@"var hideRules = ""\nexample.com\t[\"".ad\"",\""a[href=\\\""x\\\""]\""]\nb.fr\t[\""#pub\""]\n"";", script);
        Assert.Contains(@"var setRules = ""\nb.fr\t[[\""a.b\"",\""undefined\""]]\n"";", script);
    }
}
