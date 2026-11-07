using AcademicPerformance.Domain.Entities;
using AcademicPerformance.Domain.Enums;

namespace AcademicPerformance.Tests;

/// <summary>Builds quizzes, students and attempts for engine tests. Every question's correct answer is "A".</summary>
internal static class TestData
{
    public static readonly DateTime Now = new(2026, 10, 21, 12, 0, 0);
    private static readonly string[] Options = { "A", "B", "C", "D" };

    public static AppUser Student(int id) =>
        new() { Id = id, Name = $"طالب {id}", Username = $"s{id}", Role = UserRole.Student };

    /// <summary>An already-closed quiz, so every student counts it as eligible.</summary>
    public static Quiz Quiz(int id, int questions, int daysAgo = 10) => new()
    {
        Id = id,
        CourseId = 1,
        Title = $"اختبار {id}",
        StartDate = Now.AddDays(-daysAgo),
        EndDate = Now.AddDays(-daysAgo + 1),
        DurationMinutes = 30,
        Questions = Enumerable.Range(0, questions).Select(i => new QuizQuestion
        {
            Order = i + 1, Text = $"سؤال {i + 1}", Options = Options.ToList(), CorrectAnswer = "A"
        }).ToList()
    };

    /// <summary>The first <paramref name="correct"/> questions answered "A" (right), the rest <paramref name="wrongAnswer"/>.</summary>
    public static QuizAttempt Attempt(Quiz quiz, AppUser student, int correct, string wrongAnswer = "B",
        TimeSpan? duration = null, int? id = null)
    {
        var submitted = quiz.StartDate.AddHours(2).AddMinutes(student.Id);
        return new QuizAttempt
        {
            Id = id ?? quiz.Id * 1000 + student.Id,
            QuizId = quiz.Id,
            StudentId = student.Id,
            Score = correct,
            TotalQuestions = quiz.Questions.Count,
            StartedAt = submitted - (duration ?? TimeSpan.FromMinutes(10)),
            SubmittedAt = submitted,
            Answers = Enumerable.Range(0, quiz.Questions.Count).ToDictionary(i => i, i => i < correct ? "A" : wrongAnswer)
        };
    }
}

/// <summary>A clock tests can move forward by hand.</summary>
internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// Sets the UI culture that AppState messages are read in, and restores the previous one on Dispose.
/// Test classes set Arabic in their constructor so results don't depend on the machine's culture.
/// </summary>
internal sealed class UiCulture : IDisposable
{
    private readonly System.Globalization.CultureInfo _before = System.Globalization.CultureInfo.CurrentUICulture;
    public UiCulture(string name) => System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(name);
    public void Dispose() => System.Globalization.CultureInfo.CurrentUICulture = _before;
}
