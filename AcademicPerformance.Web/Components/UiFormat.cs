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

    /// <summary>CSS class for a percentage: good / mid / bad.</summary>
    public static string ScoreClass(double pct) => pct >= 75 ? "good" : pct >= 50 ? "mid" : "bad";

    public static string ScoreBadge(double pct) => pct >= 75 ? "badge-green" : pct >= 50 ? "badge-orange" : "badge-red";

    public static string Date(DateTime d) => d.ToString("yyyy/MM/dd HH:mm");
}
