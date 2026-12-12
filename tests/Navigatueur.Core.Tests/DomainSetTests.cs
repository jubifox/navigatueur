using System.Text;
using Navigatueur.Core.Sites;
using Xunit;

namespace Navigatueur.Core.Tests;

public class DomainSetTests
{
    [Fact]
    public void Covers_TheDomainAndWhatIsUnderIt()
    {
        var set = DomainSet.From(new[] { "example.com", "ads.site.fr", "xn--exmple-cua.com" });

        Assert.True(set.Covers("example.com"));
        Assert.True(set.Covers("a.b.Example.COM"));
        Assert.True(set.Covers("ads.site.fr"));
        Assert.True(set.Covers("xn--exmple-cua.com"));
        Assert.False(set.Covers("site.fr"));
        Assert.False(set.Covers("notexample.com"));
        Assert.False(set.Covers("example.com.evil.org"));
        Assert.False(set.Covers("com"));
        Assert.False(set.Covers(""));
        Assert.False(set.Covers(null));
    }

    [Fact]
    public void Parse_ReadsOneDomainPerLine()
    {
        var file = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("one.com\r\n\r\n# un commentaire\n  Two.com \none.com\nlast.com")).ToArray();

        var set = DomainSet.Parse(file);

        Assert.Equal(3, set.Count);
        Assert.True(set.Covers("one.com"));
        Assert.True(set.Covers("two.com"));
        Assert.True(set.Covers("www.last.com"));
        Assert.False(set.Covers("un commentaire"));
    }

    [Fact]
    public void AnEmptyList_CoversNothing()
    {
        Assert.Equal(0, DomainSet.Parse(default).Count);
        Assert.False(DomainSet.Empty.Covers("example.com"));
    }
}
