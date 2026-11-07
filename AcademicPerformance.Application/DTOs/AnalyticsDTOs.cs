namespace AcademicPerformance.Application.DTOs;

// ═══════════════════════════════════════════════════════════
// Output models of AIAnalyticsEngine. Scores and rates are percentages (0–100) unless noted.
// Labels (clusters, tiers, trends, anomaly types…) are enums; the UI turns them into text.
// ═══════════════════════════════════════════════════════════

/// <summary>K-Means group, best first (the numeric value is also the display order and colour index).</summary>
public enum ClusterGroup { Excellent = 0, Average = 1, NeedsSupport = 2 }

/// <summary>Rasch ability tier, highest first.</summary>
public enum AbilityTier { Advanced, AboveAverage, Average, Beginner }

/// <summary>Direction of a student's Holt trend.</summary>
public enum ScoreTrend { Improving, Stable, Declining }

/// <summary>Mastery band of one quiz score.</summary>
public enum MasteryLevel { Mastered, Progressing, NeedsReview }

/// <summary>Algorithm 1 — K-Means cluster assignment for one student.</summary>
public class StudentCluster
{
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public ClusterGroup Cluster { get; set; }
    public double AvgScore { get; set; }
    public double StdDev { get; set; }
    public double ParticipationRate { get; set; }
    public double PwAvgScore { get; set; }
    public int Attempts { get; set; }
}

/// <summary>Algorithm 2 — one question recommended for review.</summary>
public class RecommendedItem
{
    public int QuizId { get; set; }
    public string QuizTitle { get; set; } = "";
    public int QuestionIndex { get; set; }
    public string QuestionText { get; set; } = "";
    public string CorrectAnswer { get; set; } = "";
    /// <summary>1 = answered wrong; for unattempted quizzes, the error probability estimated from similar students.</summary>
    public double PersonalError { get; set; }
    /// <summary>True when the student has not taken the quiz and the error is predicted by collaborative filtering.</summary>
    public bool IsPredicted { get; set; }
    public double ClassErrorRate { get; set; }
    public double Score { get; set; }
}

/// <summary>Algorithm 2 — collaborative-filtering recommendations for one student.</summary>
public class PersonalRecommendation
{
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public List<RecommendedItem> Items { get; set; } = new();
    /// <summary>Students with the most similar error pattern (cosine similarity) — candidate study partners.</summary>
    public List<string> SimilarStudents { get; set; } = new();
    /// <summary>One-line advice, written in the report language.</summary>
    public string Summary { get; set; } = "";
}

/// <summary>Algorithm 2 — a question that ≥ 40% of the class got wrong, with the students who missed it.</summary>
public class WeakTopicGroup
{
    public int QuizId { get; set; }
    public string QuizTitle { get; set; } = "";
    public int QuestionIndex { get; set; }
    public string QuestionText { get; set; } = "";
    public string CorrectAnswer { get; set; } = "";
    public double ClassErrorRate { get; set; }
    public string MostCommonWrongAnswer { get; set; } = "";
    public List<int> StudentIds { get; set; } = new();
    public List<string> StudentNames { get; set; } = new();
}

/// <summary>Algorithm 3 — predicted score on the next quiz.</summary>
public class StudentPrediction
{
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public double PredictedScore { get; set; }
    public double LowerBound { get; set; }
    public double UpperBound { get; set; }
    public double ConfidencePct { get; set; }
    public ScoreTrend Trend { get; set; }
    /// <summary>Holt's smoothed level ℓ — the model's estimate of the student's current score.</summary>
    public double Level { get; set; }
    /// <summary>Holt's smoothed trend b, in points per quiz (beyond ±2 it drives <see cref="Trend"/>).</summary>
    public double TrendPerQuiz { get; set; }
    public int AttemptCount { get; set; }
    public double LastScore { get; set; }
}

public enum AnomalyType { TooFast, SuddenDrop, SuddenSpike, AnswerSimilarity, LowParticipation }
public enum AnomalySeverity { Medium, High }

/// <summary>Algorithm 4 — a suspicious or concerning pattern.</summary>
public class AnomalyAlert
{
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public AnomalyType Type { get; set; }
    public AnomalySeverity Severity { get; set; }
    /// <summary>Details with the numbers behind the alert, written in the report language.</summary>
    public string Description { get; set; } = "";
    public string QuizTitle { get; set; } = "";
}

/// <summary>Algorithm 5 — Rasch (1PL) ability estimate.</summary>
public class StudentAbility
{
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public double Theta { get; set; }
    public double AbilityPercentile { get; set; }
    public AbilityTier Tier { get; set; }
    /// <summary>Written in the report language.</summary>
    public string RecommendedDifficulty { get; set; } = "";
    public int QuestionsAnswered { get; set; }
}

/// <summary>Algorithm 7 — students × quizzes mastery (percent correct). A null cell means the quiz was not taken.</summary>
public class TopicMasteryMatrix
{
    public int[] StudentIds { get; set; } = Array.Empty<int>();
    public string[] StudentNames { get; set; } = Array.Empty<string>();
    public string[] QuizTitles { get; set; } = Array.Empty<string>();
    public double?[][] Matrix { get; set; } = Array.Empty<double?[]>();
    public double?[] ClassAvgPerQuiz { get; set; } = Array.Empty<double?>();

    public static MasteryLevel Level(double pct) =>
        pct >= 80 ? MasteryLevel.Mastered : pct >= 60 ? MasteryLevel.Progressing : MasteryLevel.NeedsReview;
}

/// <summary>Algorithm 6 — the 8 key indicators plus the Class Health Score.</summary>
public class KeyIndicators
{
    public double ParticipationWeightedAverage { get; set; }
    public double StandardDeviation { get; set; }
    /// <summary>Slope of the per-quiz class average, in points per quiz.</summary>
    public double LearningVelocity { get; set; }
    /// <summary>Percent change between the first and the latest quiz averages.</summary>
    public double PerformanceImprovementRate { get; set; }
    public int AtRiskCount { get; set; }
    public int ExcellentCount { get; set; }
    public double PredictedNextQuizAverage { get; set; }
    /// <summary>Back-tested mean absolute error of the grade model; null when no student has two or more attempts.</summary>
    public double? ModelAccuracyMAE { get; set; }
    public double ClassHealthScore { get; set; }
    public double ClassAverage { get; set; }
    public double ParticipationRate { get; set; }
}

/// <summary>Algorithm 6 — one section of the generated report (Arabic or English).</summary>
public class ReportSection
{
    public string Icon { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Paragraphs { get; set; } = new();
    public List<string> Bullets { get; set; } = new();
}

/// <summary>Everything the engine produces for one course.</summary>
public class AIAnalyticsReport
{
    public int CourseId { get; set; }
    public string CourseTitle { get; set; } = "";
    public DateTime GeneratedAt { get; set; }
    public bool HasData { get; set; }
    public int StudentCount { get; set; }
    public int QuizCount { get; set; }
    public int AttemptCount { get; set; }

    public int ClusterCount { get; set; }
    public double SilhouetteScore { get; set; }
    public List<StudentCluster> Clusters { get; set; } = new();
    public List<PersonalRecommendation> Recommendations { get; set; } = new();
    public List<WeakTopicGroup> WeakTopicGroups { get; set; } = new();
    public List<StudentPrediction> Predictions { get; set; } = new();
    public List<AnomalyAlert> Anomalies { get; set; } = new();
    public List<StudentAbility> Abilities { get; set; } = new();
    public TopicMasteryMatrix Mastery { get; set; } = new();
    public KeyIndicators Indicators { get; set; } = new();
    public List<ReportSection> Sections { get; set; } = new();
}
