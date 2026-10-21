using AcademicPerformance.Application.DTOs;
using AcademicPerformance.Application.Services;
using AcademicPerformance.Domain.Entities;
using FluentAssertions;
using static AcademicPerformance.Tests.TestData;

namespace AcademicPerformance.Tests;

public class AIAnalyticsEngineTests
{
    private readonly AIAnalyticsEngine _engine = new();

    private AIAnalyticsReport Run(List<Quiz> quizzes, List<QuizAttempt> attempts, List<AppUser> students) =>
        _engine.Analyze(1, "مقرر تجريبي", quizzes, attempts, students, Now);

    [Fact]
    public void KMeansClusteringTest_TenStudentsInThreeScoreBands_ProducesThreeClusters()
    {
        var quiz = Quiz(1, questions: 10);
        int[] scores = { 10, 10, 9, 7, 7, 6, 3, 3, 2, 3 };
        var students = Enumerable.Range(1, scores.Length).Select(Student).ToList();
        var attempts = students.Select((s, i) => Attempt(quiz, s, scores[i])).ToList();

        var report = Run(new() { quiz }, attempts, students);

        report.ClusterCount.Should().Be(3);
        report.Clusters.Should().HaveCount(10);
        report.Clusters.Select(c => c.ClusterRank).Distinct().Should().HaveCount(3);
        // High scorers land in المتميزون, the lowest band in يحتاجون دعم.
        report.Clusters.Where(c => c.StudentId <= 3).Should().OnlyContain(c => c.Cluster == "المتميزون");
        report.Clusters.Where(c => c.StudentId >= 7).Should().OnlyContain(c => c.Cluster == "يحتاجون دعم");
        report.SilhouetteScore.Should().BeGreaterThan(0.5);
    }

    [Fact]
    public void PredictiveModelTest_SteadilyRisingScores_PredictsAboveLastScore()
    {
        var student = Student(1);
        // 20 questions each → 60%, 65%, 70%, 75%, oldest first.
        var quizzes = Enumerable.Range(1, 4).Select(i => Quiz(i, questions: 20, daysAgo: 40 - i * 7)).ToList();
        var attempts = quizzes.Select((q, i) => Attempt(q, student, 12 + i)).ToList();

        var prediction = Run(quizzes, attempts, new() { student }).Predictions.Single();

        // Holt tracks the steady +5/quiz exactly: level 75, trend 5; forecast = 75 + φ(0.8)×5 = 79.
        prediction.PredictedScore.Should().BeGreaterThan(75);
        prediction.PredictedScore.Should().BeApproximately(79, 0.1);
        prediction.Level.Should().BeApproximately(75, 0.1);
        prediction.TrendPerQuiz.Should().BeApproximately(5, 0.01);
        prediction.Trend.Should().Be("تحسن");
        prediction.LowerBound.Should().BeLessThan(prediction.PredictedScore);
        prediction.UpperBound.Should().BeGreaterThan(prediction.PredictedScore);
    }

    [Fact]
    public void AnomalyDetectionTest_TenSecondsForTenQuestions_IsFlaggedTooFast()
    {
        var quiz = Quiz(1, questions: 10);
        var fast = Student(1);
        var normal = Student(2);
        var attempts = new List<QuizAttempt>
        {
            Attempt(quiz, fast, 9, duration: TimeSpan.FromSeconds(10)),
            Attempt(quiz, normal, 8, duration: TimeSpan.FromMinutes(12)),
        };

        var anomalies = Run(new() { quiz }, attempts, new() { fast, normal }).Anomalies;

        anomalies.Should().ContainSingle(a => a.Type == AnomalyType.TooFast)
            .Which.Should().Match<AnomalyAlert>(a => a.StudentId == fast.Id && a.Severity == AnomalySeverity.High);
        anomalies.Should().NotContain(a => a.Type == AnomalyType.TooFast && a.StudentId == normal.Id);
    }

    [Fact]
    public void CollaborativeFilteringTest_ThreeStudentsWithSameWrongAnswers_CreateWeakTopicGroup()
    {
        var quiz = Quiz(1, questions: 4);
        var students = Enumerable.Range(1, 4).Select(Student).ToList();
        // Students 1–3 get the last two questions wrong with the same option "B"; student 4 gets everything right.
        var attempts = students.Take(3).Select(s => Attempt(quiz, s, correct: 2, wrongAnswer: "B")).ToList();
        attempts.Add(Attempt(quiz, students[3], correct: 4));

        var report = Run(new() { quiz }, attempts, students);

        report.WeakTopicGroups.Should().HaveCount(2);
        var group = report.WeakTopicGroups.First(g => g.QuestionIndex == 2);
        group.ClassErrorRate.Should().Be(75);
        group.StudentIds.Should().BeEquivalentTo(new[] { 1, 2, 3 });
        group.MostCommonWrongAnswer.Should().Be("B");
        // Each of the three gets those questions recommended for review.
        report.Recommendations.Where(r => r.StudentId <= 3)
            .Should().OnlyContain(r => r.Items.Any(i => i.QuestionIndex == 2 && !i.IsPredicted));
    }

    [Fact]
    public void IRTTest_AllCorrectStudent_HasHigherThetaThanAllWrongStudent()
    {
        var quiz = Quiz(1, questions: 5);
        var strong = Student(1);
        var weak = Student(2);
        var attempts = new List<QuizAttempt> { Attempt(quiz, strong, 5), Attempt(quiz, weak, 0) };

        var abilities = Run(new() { quiz }, attempts, new() { strong, weak }).Abilities;

        var strongTheta = abilities.Single(a => a.StudentId == strong.Id);
        var weakTheta = abilities.Single(a => a.StudentId == weak.Id);
        strongTheta.Theta.Should().BeGreaterThan(weakTheta.Theta);
        strongTheta.AbilityPercentile.Should().BeGreaterThan(weakTheta.AbilityPercentile);
    }

    [Fact]
    public void Analyze_WithNoAttempts_ReturnsNoDataReport()
    {
        var report = Run(new() { Quiz(1, 5) }, new(), new() { Student(1) });

        report.HasData.Should().BeFalse();
        report.Sections.Should().ContainSingle();
    }

    [Fact]
    public void PredictiveModelTest_DecliningScores_PredictsBelowLastScoreAndFlagsDecline()
    {
        var student = Student(1);
        var quizzes = Enumerable.Range(1, 4).Select(i => Quiz(i, questions: 20, daysAgo: 40 - i * 7)).ToList();
        // 80%, 75%, 70%, 65%
        var attempts = quizzes.Select((q, i) => Attempt(q, student, 16 - i)).ToList();

        var prediction = Run(quizzes, attempts, new() { student }).Predictions.Single();

        prediction.PredictedScore.Should().BeApproximately(61, 0.1);
        prediction.Trend.Should().Be("تراجع");
    }

    [Fact]
    public void PredictiveModelTest_SingleAttempt_PredictsThatScoreWithNoTrend()
    {
        var quiz = Quiz(1, questions: 10);
        var student = Student(1);

        var prediction = Run(new() { quiz }, new() { Attempt(quiz, student, 7) }, new() { student }).Predictions.Single();

        prediction.PredictedScore.Should().Be(70);
        prediction.TrendPerQuiz.Should().Be(0);
        prediction.Trend.Should().Be("استقرار");
    }
}
