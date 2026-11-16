using Ganss.Xss;
using Markdig;

namespace AcademicPerformance.Web.Services;

/// <summary>
/// Turns AI answers (Markdown) into safe HTML for display with <c>MarkupString</c>.
/// Two layers: Markdig escapes any raw HTML in the input, then HtmlSanitizer strips whatever
/// Markdown itself can produce that is unsafe (e.g. <c>[x](javascript:...)</c> links).
/// </summary>
public static class MarkdownRenderer
{
    // Single newlines become line breaks: AI answers and the local fallbacks use one line per point.
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();

    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    private static HtmlSanitizer CreateSanitizer()
    {
        // Library defaults (http/https only, no scripts, frames or event handlers), plus:
        // no images (an AI answer must not make the browser fetch external URLs) and no inline styles.
        var options = new HtmlSanitizerOptions();
        options.AllowedTags.Remove("img");
        options.AllowedAttributes.Remove("style");
        return new HtmlSanitizer(options);
    }

    public static string ToSafeHtml(string? markdown) =>
        string.IsNullOrWhiteSpace(markdown) ? "" : Sanitizer.Sanitize(Markdown.ToHtml(markdown, Pipeline));
}
