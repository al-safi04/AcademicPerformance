using AcademicPerformance.Web.Services;
using AngleSharp.Html.Parser;
using FluentAssertions;

namespace AcademicPerformance.Tests;

public class MarkdownRendererTests
{
    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument($"<body>{html}</body>");

    /// <summary>No executable element, event handler or script URL may survive, whatever the text shows.</summary>
    private static void ShouldBeInert(string html)
    {
        var doc = Parse(html);
        doc.QuerySelectorAll("script, iframe, img, object, embed, style, form").Should().BeEmpty();
        foreach (var el in doc.Body!.QuerySelectorAll("*"))
            foreach (var attr in el.Attributes)
            {
                attr.Name.Should().NotStartWith("on", $"<{el.LocalName}> must not keep event handlers");
                attr.Value.TrimStart().Should().NotStartWithEquivalentOf("javascript:");
            }
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<iframe src=\"https://evil.example\"></iframe>")]
    [InlineData("<a href=\"#\" onclick=\"alert(1)\">click</a>")]
    [InlineData("<div onmouseover=\"alert(1)\">hover</div>")]
    [InlineData("[click](javascript:alert(1))")]
    [InlineData("[click](JaVaScRiPt:alert(1))")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    [InlineData("![x](https://evil.example/track.png)")]
    [InlineData("**bold** <script>alert(1)</script> text")]
    public void Xss_payloads_are_neutralized(string markdown)
    {
        ShouldBeInert(MarkdownRenderer.ToSafeHtml(markdown));
    }

    [Fact]
    public void Raw_html_is_shown_as_text_not_executed()
    {
        var html = MarkdownRenderer.ToSafeHtml("<script>alert(1)</script>");

        Parse(html).Body!.TextContent.Should().Contain("<script>alert(1)</script>");
    }

    [Fact]
    public void Javascript_link_keeps_its_text_but_loses_the_url()
    {
        var a = Parse(MarkdownRenderer.ToSafeHtml("[click](javascript:alert(1))")).QuerySelector("a");

        a.Should().NotBeNull();
        a!.TextContent.Should().Be("click");
        a.HasAttribute("href").Should().BeFalse();
    }

    [Fact]
    public void Formatting_still_renders()
    {
        var doc = Parse(MarkdownRenderer.ToSafeHtml(
            "## العنوان\n\n**مهم** و *مائل*\n\n1. أولاً\n2. ثانياً\n\n- نقطة\n\n`code` and\n\n```\nvar x = 1;\n```\n\n[link](https://example.com)"));

        doc.QuerySelector("h2")!.TextContent.Should().Be("العنوان");
        doc.QuerySelector("strong")!.TextContent.Should().Be("مهم");
        doc.QuerySelector("em").Should().NotBeNull();
        doc.QuerySelectorAll("ol li").Should().HaveCount(2);
        doc.QuerySelectorAll("ul li").Should().HaveCount(1);
        doc.QuerySelector("p code")!.TextContent.Should().Be("code");
        doc.QuerySelector("pre code")!.TextContent.Should().Contain("var x = 1;");
        doc.QuerySelector("a")!.GetAttribute("href").Should().Be("https://example.com");
    }

    [Fact]
    public void Single_newlines_become_line_breaks()
    {
        Parse(MarkdownRenderer.ToSafeHtml("• one\n• two")).QuerySelectorAll("br").Should().HaveCount(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_input_gives_empty_output(string? markdown)
    {
        MarkdownRenderer.ToSafeHtml(markdown).Should().BeEmpty();
    }
}
