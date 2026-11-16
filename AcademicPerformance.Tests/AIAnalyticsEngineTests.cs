using System.Globalization;
using System.Text.RegularExpressions;
using AcademicPerformance.Application.DTOs;
using AcademicPerformance.Application.Services;
using AcademicPerformance.Domain.Entities;
using FluentAssertions;
using static AcademicPerformance.Tests.TestData;

namespace AcademicPerformance.Tests;

public class AIAnalyticsEngineTests
{
    private readonly AIAnalyticsEngine _engine = new();

    private static readonly CultureInfo Arabic = new("ar-JO");
    private static readonly CultureInfo English = new("en");

    private AIAnalyticsReport Run(List<Quiz> quizzes, List<QuizAttempt> attempts, List<AppUser> students) =>
        _engine.Analyze(1, "مقرر تجريبي", quizzes, attempts, students, Now, Arabic);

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
        report.Clusters.Select(c => c.Cluster).Distinct().Should().HaveCount(3);
        // High scorers land in Excellent, the lowest band in NeedsSupport.
        report.Clusters.Where(c => c.StudentId <= 3).Should().OnlyContain(c => c.Cluster == ClusterGroup.Excellent);
        report.Clusters.Where(c => c.StudentId >= 7).Should().OnlyContain(c => c.Cluster == ClusterGroup.NeedsSupport);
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
        prediction.Trend.Should().Be(ScoreTrend.Improving);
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
        prediction.Trend.Should().Be(ScoreTrend.Declining);
    }

    [Fact]
    public void PredictiveModelTest_SingleAttempt_PredictsThatScoreWithNoTrend()
    {
        var quiz = Quiz(1, questions: 10);
        var student = Student(1);

        var prediction = Run(new() { quiz }, new() { Attempt(quiz, student, 7) }, new() { student }).Predictions.Single();

        prediction.PredictedScore.Should().Be(70);
        prediction.TrendPerQuiz.Should().Be(0);
        prediction.Trend.Should().Be(ScoreTrend.Stable);
    }

    // ── Report language ──

    private static readonly Regex ArabicLetters = new(@"[؀-ۿ]");
    private static readonly Regex Numbers = new(@"\d+(\.\d+)?");

    /// <summary>
    /// Eight students over three quizzes with Latin names and titles (so any Arabic in the output came from the engine):
    /// strong, average and weak students, one who skipped two quizzes, and one who rushed a quiz.
    /// </summary>
    private static (List<Quiz>, List<QuizAttempt>, List<AppUser>) MixedClass()
    {
        var quizzes = Enumerable.Range(1, 3).Select(i => Quiz(i, questions: 10, daysAgo: 30 - i * 7)).ToList();
        foreach (var q in quizzes)
        {
            q.Title = $"Quiz {q.Id}";
            foreach (var question in q.Questions) question.Text = $"Question {question.Order}";
        }
        var students = Enumerable.Range(1, 8).Select(Student).ToList();
        students.ForEach(s => s.Name = $"Student {s.Id}");
        int[][] scores =
        {
            new[] { 10, 9, 10 }, new[] { 9, 9, 8 }, new[] { 7, 6, 7 }, new[] { 6, 7, 6 },
            new[] { 5, 4, 3 }, new[] { 3, 3, 2 }, new[] { 4, 0, 0 }, new[] { 8, 8, 9 }
        };
        var attempts = new List<QuizAttempt>();
        for (int s = 0; s < students.Count; s++)
            for (int q = 0; q < quizzes.Count; q++)
            {
                if (s == 6 && q > 0) continue; // student 7 skipped quizzes 2 and 3
                var rushed = s == 7 && q == 2 ? TimeSpan.FromSeconds(20) : (TimeSpan?)null;
                attempts.Add(Attempt(quizzes[q], students[s], scores[s][q], duration: rushed));
            }
        return (quizzes, attempts, students);
    }

    private AIAnalyticsReport RunMixed(CultureInfo culture)
    {
        var (quizzes, attempts, students) = MixedClass();
        return _engine.Analyze(1, "Data Structures", quizzes, attempts, students, Now, culture);
    }

    private static IEnumerable<string> AllText(AIAnalyticsReport r) =>
        r.Sections.SelectMany(s => s.Paragraphs.Concat(s.Bullets).Prepend(s.Title))
            .Concat(r.Recommendations.Select(x => x.Summary))
            .Concat(r.Anomalies.Select(a => a.Description))
            .Concat(r.Abilities.Select(a => a.RecommendedDifficulty));

    [Fact]
    public void Report_InEnglish_HasNoArabicText()
    {
        var report = RunMixed(English);

        report.Sections.Select(s => s.Title).Should().Equal(
            "Executive summary", "Strengths", "Weaknesses", "Recommendations", "Forecast");
        report.Anomalies.Should().Contain(a => a.Type == AnomalyType.TooFast && a.Description.StartsWith("Finished the quiz in 20s"));
        report.Anomalies.Should().Contain(a => a.Type == AnomalyType.LowParticipation && a.Description == "Took 1 of 3 available quizzes (33.3%).");
        AllText(report).Should().OnlyContain(text => !ArabicLetters.IsMatch(text));
    }

    [Fact]
    public void Report_InArabic_UsesArabicText()
    {
        var report = RunMixed(Arabic);

        report.Sections.Select(s => s.Title).Should().Equal(
            "الملخص التنفيذي", "نقاط القوة", "نقاط الضعف", "التوصيات", "التوقعات");
        report.Anomalies.Should().Contain(a => a.Type == AnomalyType.TooFast && a.Description.StartsWith("أنهى الاختبار في 20ث"));
        report.Anomalies.Should().Contain(a => a.Type == AnomalyType.LowParticipation && a.Description == "شارك في 1 من 3 اختبارات متاحة (33.3%).");
        report.Recommendations.Should().OnlyContain(r => ArabicLetters.IsMatch(r.Summary));
    }

    [Fact]
    public void Report_InBothLanguages_HasTheSameResultsAndNumbers()
    {
        var ar = RunMixed(Arabic);
        var en = RunMixed(English);

        en.Indicators.Should().BeEquivalentTo(ar.Indicators);
        en.Clusters.Should().BeEquivalentTo(ar.Clusters, o => o.WithStrictOrdering());
        en.Predictions.Should().BeEquivalentTo(ar.Predictions, o => o.WithStrictOrdering());
        en.Abilities.Select(a => (a.StudentId, a.Tier, a.Theta)).Should().Equal(ar.Abilities.Select(a => (a.StudentId, a.Tier, a.Theta)));
        en.Anomalies.Select(a => (a.StudentId, a.Type, a.Severity)).Should().Equal(ar.Anomalies.Select(a => (a.StudentId, a.Type, a.Severity)));
        // Each report section quotes the same numbers, whatever the word order of the language.
        en.Sections.Should().HaveSameCount(ar.Sections);
        for (int i = 0; i < en.Sections.Count; i++)
            SectionNumbers(en.Sections[i]).Should().Equal(SectionNumbers(ar.Sections[i]), en.Sections[i].Title);
    }

    private static List<string> SectionNumbers(ReportSection s) =>
        s.Paragraphs.Concat(s.Bullets).SelectMany(t => Numbers.Matches(t).Select(m => m.Value)).Order().ToList();

    [Fact]
    public void Report_InEnglish_IsolatesAnArabicCourseTitle()
    {
        var (quizzes, attempts, students) = MixedClass();
        var report = _engine.Analyze(1, "بحوث ومشروع تخرج 1", quizzes, attempts, students, Now, English);

        // Without the isolate the trailing "1" jumps to the start of the title in an LTR sentence.
        report.Sections[0].Paragraphs[0].Should().Contain("“⁨بحوث ومشروع تخرج 1⁩”");
    }

    [Fact]
    public void NoDataReport_FollowsTheRequestedLanguage()
    {
        var en = _engine.Analyze(1, "Data Structures", new List<Quiz> { Quiz(1, 5) }, new List<QuizAttempt>(), new List<AppUser> { Student(1) }, Now, English);
        var ar = _engine.Analyze(1, "Data Structures", new List<Quiz> { Quiz(1, 5) }, new List<QuizAttempt>(), new List<AppUser> { Student(1) }, Now, Arabic);

        en.Sections.Single().Title.Should().Be("Not enough data");
        ar.Sections.Single().Title.Should().Be("لا توجد بيانات كافية");
    }
}
