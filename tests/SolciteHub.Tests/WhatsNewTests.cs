using SolciteHub.Core;

namespace SolciteHub.Tests;

public sealed class WhatsNewTests
{
    [Fact]
    public void ReadsTheTitleTextPictureAndLink()
    {
        var news = WhatsNew.Parse("""
            <!-- # Not this one -->
            # Big **news**

            ![a picture](docs/whats-new/a.jpg)

            - First, see [the docs](docs/wiki/Home.md)
            Second

            [Read more](https://example.com/news)
            """, WhatsNew.Source)!;

        Assert.Equal("Big news", news.Title);
        Assert.Equal("https://raw.githubusercontent.com/Rolbubx/Solcite-Engine/main/docs/whats-new/a.jpg", news.Picture!.AbsoluteUri);
        Assert.Equal("the docs", news.LinkText);
        Assert.Equal(new[] { "•  First, see the docs", "Second", "Read more" }, news.Lines);
    }

    [Fact]
    public void ALinkOnItsOwnLineIsOnlyTheButton()
    {
        var news = WhatsNew.Parse("# News\nText\n[Read more](https://example.com/news)", WhatsNew.Source)!;
        Assert.Equal(("Read more", "https://example.com/news"), (news.LinkText, news.Link!.AbsoluteUri));
        Assert.Equal(new[] { "Text" }, news.Lines);
    }

    [Fact]
    public void OpensNothingButHttps()
    {
        var news = WhatsNew.Parse("# News\n![x](http://example.com/a.png)\n[run](file:///C:/Windows/notepad.exe)", WhatsNew.Source)!;
        Assert.Null(news.Picture);
        Assert.Null(news.Link);
    }

    [Fact]
    public void WithoutAHeadingThereIsNoNews() => Assert.Null(WhatsNew.Parse("<!-- # nothing yet -->\n", WhatsNew.Source));

    [Fact]
    public void ANewTextIsANewId()
    {
        string Id(string text) => WhatsNew.Parse(text, WhatsNew.Source)!.Id;
        Assert.Equal(Id("# A\nb"), Id("# A\r\nb"));
        Assert.NotEqual(Id("# A\nb"), Id("# A\nc"));
    }
}
