using AcademicPerformance.Domain.Enums;
using Microsoft.VisualBasic.FileIO;

namespace AcademicPerformance.Domain.Entities;

public class AppUser
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public UserRole Role { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class CourseModel
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public int TeacherId { get; set; }
    public string Color { get; set; } = "";
    public string Icon { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class CourseFile
{
    public int Id { get; set; }
    public int CourseId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Plain text of the file (typed content, or text extracted from an uploaded .pptx/.docx). Used by the viewer and the AI assistant.</summary>
    public string Content { get; set; } = "";
    public FileType Type { get; set; } = FileType.Other;
    public int UploadedBy { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.Now;

    /// <summary>The original uploaded file (varbinary). Null for text-only files; not loaded by list queries.</summary>
    public byte[]? FileData { get; set; }
    public string ContentType { get; set; } = "";
    public long FileSize { get; set; }
    public bool HasBinary => FileSize > 0;
}

public class StudentCourse
{
    public int StudentId { get; set; }
    public int CourseId { get; set; }
    public DateTime EnrolledAt { get; set; } = DateTime.Now;
}

public class QuizQuestion
{
    public int Order { get; set; }
    public string Text { get; set; } = "";
    public List<string> Options { get; set; } = new();
    public string CorrectAnswer { get; set; } = "";
}

public class Quiz
{
    public int Id { get; set; }
    public int CourseId { get; set; }
    public string Title { get; set; } = "";
    public int CreatedById { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public int DurationMinutes { get; set; } = 30;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<QuizQuestion> Questions { get; set; } = new();
    public bool ResultsPublished { get; set; } = false;

    public bool IsActive => DateTime.Now >= StartDate && DateTime.Now <= EndDate;
    public bool IsUpcoming => DateTime.Now < StartDate;
    public bool IsExpired => DateTime.Now > EndDate;
    public string StatusLabel => IsActive ? "نشط الآن" : IsUpcoming ? "قادم" : "انتهى";
    public string StatusClass => IsActive ? "qs-active" : IsUpcoming ? "qs-pending" : "qs-ended";

    public int RemainingSecondsFromNow()
    {
        var r = (EndDate - DateTime.Now).TotalSeconds;
        return r > 0 ? (int)r : 0;
    }

    public int EffectiveSecondsForStudent() =>
        Math.Min(DurationMinutes * 60, RemainingSecondsFromNow());
}

public class QuizAttempt
{
    public int Id { get; set; }
    public int QuizId { get; set; }
    public int StudentId { get; set; }
    public int Score { get; set; }
    public int TotalQuestions { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public DateTime SubmittedAt { get; set; }
    public Dictionary<int, string> Answers { get; set; } = new();

    public double Percentage => TotalQuestions > 0 ? Math.Round((double)Score / TotalQuestions * 100, 1) : 0;
    public double TimeSpentMinutes => (SubmittedAt - StartedAt).TotalMinutes;
    public string TimeSpentLabel => TimeSpentMinutes < 1
        ? $"{(int)(SubmittedAt - StartedAt).TotalSeconds}ث"
        : $"{Math.Round(TimeSpentMinutes, 1)} دقيقة";
}

public class Announcement
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public int CourseId { get; set; }
    public int CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public bool IsImportant { get; set; }
}

public class Section
{
    public int Id { get; set; }
    public int CourseId { get; set; }
    public int TeacherId { get; set; }
    public int SectionNumber { get; set; }
    public string SectionName { get; set; } = "";
    /// <summary>e.g. "2026/2027".</summary>
    public string AcademicYear { get; set; } = "";
}

public class StudentSection
{
    public int StudentId { get; set; }
    public int SectionId { get; set; }
    public DateTime EnrolledAt { get; set; } = DateTime.Now;
}
