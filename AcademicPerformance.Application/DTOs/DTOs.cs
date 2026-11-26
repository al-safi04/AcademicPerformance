namespace AcademicPerformance.Application.DTOs;

public class QuestionStat
{
    public int QuestionIndex { get; set; }
    public string QuestionText { get; set; } = "";
    public string CorrectAnswer { get; set; } = "";
    public int CorrectCount { get; set; }
    public int WrongCount { get; set; }
    public int TotalAnswered { get; set; }
    public string MostChosenWrongOption { get; set; } = "";
    public int MostChosenWrongCount { get; set; }
    public double CorrectPct => TotalAnswered > 0 ? Math.Round((double)CorrectCount / TotalAnswered * 100, 1) : 0;
    public double WrongPct => TotalAnswered > 0 ? Math.Round((double)WrongCount / TotalAnswered * 100, 1) : 0;
}

public class QuizAnalytics
{
    public int QuizId { get; set; }
    public string QuizTitle { get; set; } = "";
    public int TotalEnrolled { get; set; }
    public int TotalAttempted { get; set; }
    public double AverageScore { get; set; }
    public double AverageTimeMinutes { get; set; }
    public double MinScore { get; set; }
    public double MaxScore { get; set; }
    public int PassCount { get; set; }
    public int FailCount { get; set; }
    public double ParticipationPct => TotalEnrolled > 0 ? Math.Round((double)TotalAttempted / TotalEnrolled * 100, 1) : 0;
    public double PassRate => TotalAttempted > 0 ? Math.Round((double)PassCount / TotalAttempted * 100, 1) : 0;
    public Dictionary<string, int> GradeDistribution { get; set; } = new();
    public List<QuestionStat> QuestionStats { get; set; } = new();
    public QuestionStat? HardestQuestion => QuestionStats.OrderBy(q => q.CorrectPct).FirstOrDefault();
    public QuestionStat? EasiestQuestion => QuestionStats.OrderByDescending(q => q.CorrectPct).FirstOrDefault();
}

public class AppNotification
{
    public string Message { get; set; } = "";
    public string Type { get; set; } = "success";
}

/// <summary>One question of a student's answer review: the options, the correct answer and what the student chose (null = not answered).</summary>
public record AnswerReview(string Text, List<string> Options, string CorrectAnswer, string? MyAnswer);