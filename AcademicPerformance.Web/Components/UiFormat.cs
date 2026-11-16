using AcademicPerformance.Domain.Enums;

namespace AcademicPerformance.Web.Components;

/// <summary>Small display helpers shared by the pages.</summary>
public static class UiFormat
{
    public static string Countdown(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "00:00";
        var hms = t.TotalHours >= 1 ? $"{(int)t.TotalHours % 24:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        return t.Days > 0 ? $"{t.Days}d {hms}" : hms;
    }

    public static string FileIcon(FileType t) => t switch
    {
        FileType.PDF => "📕",
        FileType.PPT => "📙",
        FileType.Word => "📘",
        _ => "📄"
    };

    /// <summary>Outlined Material icon for a file type (design system v2: no emoji).</summary>
    public static string FileTypeIcon(FileType t) => t switch
    {
        FileType.PDF => MudBlazor.Icons.Material.Outlined.PictureAsPdf,
        FileType.PPT => MudBlazor.Icons.Material.Outlined.Slideshow,
        FileType.Word => MudBlazor.Icons.Material.Outlined.Description,
        _ => MudBlazor.Icons.Material.Outlined.InsertDriveFile
    };

    /// <summary>Index into the restrained --course-1..6 palette in app.css, stable per course.</summary>
    public static int CourseAccent(int courseId) => Math.Abs(courseId) % 6 + 1;

    /// <summary>CSS class for a percentage: good / mid / bad.</summary>
    public static string ScoreClass(double pct) => pct >= 75 ? "good" : pct >= 50 ? "mid" : "bad";

    public static string ScoreBadge(double pct) => pct >= 75 ? "badge-green" : pct >= 50 ? "badge-orange" : "badge-red";

    /// <summary>
    /// Date then time, wrapped in Unicode LTR isolates (LRI…PDI). Without them an Arabic (RTL) line lays the
    /// two number runs out right-to-left and the time shows before the date. Plain text, so it also works
    /// inside localized format strings and title attributes.
    /// </summary>
    public static string Date(DateTime d) => $"⁦{d:yyyy/MM/dd HH:mm}⁩";
}
