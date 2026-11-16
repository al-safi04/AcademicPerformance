using System.Globalization;
using System.Resources;
using AcademicPerformance.Application.DTOs;
using AcademicPerformance.Domain.Entities;

namespace AcademicPerformance.Application.Services;

/// <summary>
/// Course-level learning analytics in plain C# (no ML libraries). Seven algorithms:
/// K-Means clustering, collaborative filtering + weak-topic groups, a predictive grade model,
/// anomaly detection, Rasch 1PL ability estimation, a report generator (Arabic or English) and topic mastery.
/// The engine is stateless and deterministic (fixed random seeds), so the same data gives the same report.
/// </summary>
public sealed class AIAnalyticsEngine
{
    public const double ExcellentThreshold = 80;
    public const double AtRiskThreshold = 55;
    public const double WeakTopicErrorRate = 0.40;

    /// <summary>
    /// Report sentences from Resources/AnalyticsReport*.resx in one culture (Arabic is the neutral resource).
    /// Arguments are formatted with the invariant culture so numbers read the same in both languages, and wrapped in
    /// bidi isolates (<see cref="Bidi.Args"/>) so Arabic names in English text and negative numbers in Arabic text keep their order.
    /// </summary>
    private sealed class ReportText(CultureInfo culture)
    {
        private static readonly ResourceManager Resources =
            new("AcademicPerformance.Application.Resources.AnalyticsReport", typeof(AIAnalyticsEngine).Assembly);

        public string this[string key, params object[] args]
        {
            get
            {
                var text = Resources.GetString(key, culture) ?? key;
                return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, Bidi.Args(args, CultureInfo.InvariantCulture));
            }
        }

        public string Join(IEnumerable<string> items) => string.Join(this["ListSeparator"], items.Select(Bidi.Isolate));

        /// <summary>Up to five names, then "and N more".</summary>
        public string Names(IEnumerable<string> names)
        {
            var list = names.ToList();
            return list.Count <= 5 ? Join(list) : Join(list.Take(5)) + this["AndOthers", list.Count - 5];
        }
    }

    /// <summary>Per-student aggregates shared by all algorithms.</summary>
    private sealed class StudentData
    {
        public required AppUser User { get; init; }
        /// <summary>Attempts in chronological quiz order.</summary>
        public required List<QuizAttempt> Attempts { get; init; }
        public int Eligible { get; init; }
        public List<double> Scores => Attempts.Select(a => a.Percentage).ToList();
        public double Avg { get; init; }
        public double Std { get; init; }
        /// <summary>Fraction 0–1 of eligible quizzes attempted.</summary>
        public double Part { get; init; }
        /// <summary>Participation-weighted average: missed quizzes count as zero.</summary>
        public double PwAvg => Avg * Part;
        public int Id => User.Id;
        public string Name => User.Name;
    }

    /// <summary>One question column of the student × question error matrix.</summary>
    private sealed record Column(Quiz Quiz, int Index)
    {
        public QuizQuestion Question => Quiz.Questions[Index];
    }

    /// <param name="culture">Language of the generated text (report, summaries, descriptions); defaults to the current UI culture.</param>
    public AIAnalyticsReport Analyze(int courseId, string courseTitle, IReadOnlyList<Quiz> quizzes,
        IReadOnlyList<QuizAttempt> attempts, IReadOnlyList<AppUser> students, DateTime? now = null, CultureInfo? culture = null)
    {
        var at = now ?? DateTime.Now;
        var t = new ReportText(culture ?? CultureInfo.CurrentUICulture);
        var orderedQuizzes = quizzes.OrderBy(q => q.StartDate).ThenBy(q => q.Id).ToList();
        var quizOrder = orderedQuizzes.Select((q, i) => (q.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var studentIds = students.Select(s => s.Id).ToHashSet();
        var valid = attempts
            .Where(a => quizOrder.ContainsKey(a.QuizId) && a.TotalQuestions > 0 && studentIds.Contains(a.StudentId))
            .ToList();

        var report = new AIAnalyticsReport
        {
            CourseId = courseId,
            CourseTitle = courseTitle,
            GeneratedAt = at,
            QuizCount = quizzes.Count,
            AttemptCount = valid.Count
        };

        // A quiz is "eligible" for a student once it has closed, or as soon as they attempted it.
        var population = new List<StudentData>();
        foreach (var s in students.OrderBy(s => s.Name))
        {
            var mine = valid.Where(a => a.StudentId == s.Id)
                            .OrderBy(a => quizOrder[a.QuizId]).ThenBy(a => a.SubmittedAt).ToList();
            var attempted = mine.Select(a => a.QuizId).ToHashSet();
            int eligible = quizzes.Count(q => q.EndDate < at || attempted.Contains(q.Id));
            if (eligible == 0) continue; // nothing to judge yet
            var scores = mine.Select(a => a.Percentage).ToList();
            population.Add(new StudentData
            {
                User = s,
                Attempts = mine,
                Eligible = eligible,
                Avg = Mean(scores),
                Std = StdDev(scores),
                Part = Math.Min(1.0, (double)mine.Count / eligible)
            });
        }
        report.StudentCount = population.Count;
        report.HasData = valid.Any() && population.Any();
        if (!report.HasData)
        {
            report.Sections.Add(new ReportSection
            {
                Title = t["NoData_Title"],
                Paragraphs = { t["NoData_Text"] }
            });
            return report;
        }

        var columns = orderedQuizzes
            .Where(q => valid.Any(a => a.QuizId == q.Id))
            .SelectMany(q => q.Questions.Select((_, i) => new Column(q, i)))
            .ToList();
        var errors = BuildErrorMatrix(population, columns);
        var classStd = StdDev(valid.Select(a => a.Percentage).ToList());

        // 1 ─ K-Means
        var (clusters, k, silhouette) = RunClustering(population);
        report.Clusters = clusters;
        report.ClusterCount = k;
        report.SilhouetteScore = Math.Round(silhouette, 3);

        // 2 ─ Collaborative filtering + weak topics
        var classErr = ColumnErrorRates(errors, columns.Count);
        report.Recommendations = RunCollaborativeFiltering(population, columns, errors, classErr, t);
        report.WeakTopicGroups = FindWeakTopicGroups(population, columns, errors, classErr, valid);

        // 3 ─ Predictions
        report.Predictions = RunPredictions(population, classStd);

        // 4 ─ Anomalies
        report.Anomalies = DetectAnomalies(population, orderedQuizzes, valid, at, t);

        // 5 ─ IRT Rasch
        report.Abilities = RunRasch(population, columns, errors, t);

        // 7 ─ Topic mastery
        report.Mastery = BuildMastery(population, orderedQuizzes, valid);

        // 6 ─ Indicators + report text (uses everything above)
        report.Indicators = ComputeIndicators(population, orderedQuizzes, valid, report.Predictions, classStd);
        report.Sections = GenerateReport(report, population, columns, classErr, t);
        return report;
    }

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 1 — K-Means clustering (KMeans++ init, k ∈ {2,3} by silhouette)
    // ════════════════════════════════════════════════════════════════════

    private static readonly double[] FeatureWeights = { 1.5, 0.8, 1.2, 1.0 };

    private (List<StudentCluster>, int, double) RunClustering(List<StudentData> all)
    {
        // Students with no attempts all sit at the same zero point and would dominate the geometry
        // (k-means would just split "took a quiz" vs "didn't"). They have no performance to cluster,
        // so they go straight to NeedsSupport and k-means runs on the students who have attempts.
        var pop = all.Where(s => s.Attempts.Any()).ToList();
        var inactive = all.Where(s => !s.Attempts.Any()).Select(s => new StudentCluster
        {
            StudentId = s.Id, StudentName = s.Name, Cluster = ClusterGroup.NeedsSupport,
            ParticipationRate = R1(s.Part * 100)
        }).ToList();
        int n = pop.Count;
        if (n == 0) return (inactive, 1, 0);
        // Raw features: [AvgScore, StdDev, PwAvg, ParticipationRate]
        var raw = pop.Select(s => new[] { s.Avg, s.Std, s.PwAvg, s.Part * 100 }).ToArray();

        // Min-Max normalise each dimension, then apply the weights. (Weighting before Min-Max would be
        // cancelled out by the rescaling, so the weights are applied to the normalised [0,1] values.)
        var points = new double[n][];
        for (int i = 0; i < n; i++) points[i] = new double[4];
        for (int d = 0; d < 4; d++)
        {
            double min = raw.Min(r => r[d]), max = raw.Max(r => r[d]);
            for (int i = 0; i < n; i++)
                points[i][d] = (max - min < 1e-9 ? 0 : (raw[i][d] - min) / (max - min)) * FeatureWeights[d];
        }

        int[] labels;
        int k = 1;
        double bestSil = 0;
        bool allSame = points.All(p => Distance(p, points[0]) < 1e-9);

        if (n < 4 || allSame)
        {
            labels = new int[n]; // too few / identical points: fall back to thresholds below
        }
        else
        {
            labels = new int[n];
            bestSil = double.MinValue;
            foreach (var candidateK in new[] { 2, 3 })
            {
                if (candidateK >= n) continue;
                var (lab, _) = KMeansBest(points, candidateK, restarts: 10);
                double sil = Silhouette(points, lab, candidateK);
                if (sil > bestSil) { bestSil = sil; labels = lab; k = candidateK; }
            }
        }

        // Name clusters by the mean PwAvg of their members (highest = Excellent).
        var rankOfLabel = new Dictionary<int, int>();
        if (k > 1)
        {
            var order = Enumerable.Range(0, k)
                .Select(c => (c, mean: Mean(Enumerable.Range(0, n).Where(i => labels[i] == c).Select(i => pop[i].PwAvg).ToList())))
                .OrderByDescending(x => x.mean).ToList();
            if (k == 3)
            {
                for (int r = 0; r < 3; r++) rankOfLabel[order[r].c] = r;
            }
            else
            {
                rankOfLabel[order[0].c] = 0;                               // top group
                rankOfLabel[order[1].c] = order[1].mean < 60 ? 2 : 1;      // lower group: support or average
            }
        }

        var result = new List<StudentCluster>();
        for (int i = 0; i < n; i++)
        {
            var s = pop[i];
            int rank = k > 1 ? rankOfLabel[labels[i]]
                : s.PwAvg >= ExcellentThreshold ? 0 : s.PwAvg < AtRiskThreshold ? 2 : 1;
            result.Add(new StudentCluster
            {
                StudentId = s.Id, StudentName = s.Name, Cluster = (ClusterGroup)rank,
                AvgScore = R1(s.Avg), StdDev = R1(s.Std), ParticipationRate = R1(s.Part * 100),
                PwAvgScore = R1(s.PwAvg), Attempts = s.Attempts.Count
            });
        }
        result.AddRange(inactive);
        return (result.OrderBy(c => c.Cluster).ThenByDescending(c => c.PwAvgScore).ToList(), k, bestSil);
    }

    private static (int[] labels, double inertia) KMeansBest(double[][] points, int k, int restarts)
    {
        int[] best = Array.Empty<int>();
        double bestInertia = double.MaxValue;
        for (int seed = 1; seed <= restarts; seed++)
        {
            var (lab, inertia) = KMeans(points, k, new Random(seed));
            if (inertia < bestInertia) { bestInertia = inertia; best = lab; }
        }
        return (best, bestInertia);
    }

    private static (int[] labels, double inertia) KMeans(double[][] points, int k, Random rng)
    {
        int n = points.Length, dims = points[0].Length;

        // KMeans++: first centre uniformly, then proportional to squared distance to the nearest centre.
        var centres = new List<double[]> { (double[])points[rng.Next(n)].Clone() };
        while (centres.Count < k)
        {
            var d2 = points.Select(p => centres.Min(c => Distance2(p, c))).ToArray();
            double total = d2.Sum(), pick = rng.NextDouble() * total, acc = 0;
            int chosen = n - 1;
            for (int i = 0; i < n && total > 0; i++) { acc += d2[i]; if (acc >= pick) { chosen = i; break; } }
            centres.Add((double[])points[chosen].Clone());
        }

        var labels = new int[n];
        for (int iter = 0; iter < 100; iter++)
        {
            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                int nearest = 0;
                for (int c = 1; c < k; c++)
                    if (Distance2(points[i], centres[c]) < Distance2(points[i], centres[nearest])) nearest = c;
                if (labels[i] != nearest || iter == 0) { changed |= labels[i] != nearest; labels[i] = nearest; }
            }
            for (int c = 0; c < k; c++)
            {
                var members = Enumerable.Range(0, n).Where(i => labels[i] == c).ToList();
                if (members.Count == 0)
                {
                    // Empty cluster: re-seed with the point farthest from its centre.
                    int far = Enumerable.Range(0, n).OrderByDescending(i => Distance2(points[i], centres[labels[i]])).First();
                    centres[c] = (double[])points[far].Clone();
                    labels[far] = c;
                    changed = true;
                    continue;
                }
                for (int d = 0; d < dims; d++) centres[c][d] = members.Average(i => points[i][d]);
            }
            if (!changed && iter > 0) break;
        }
        double inertia = Enumerable.Range(0, n).Sum(i => Distance2(points[i], centres[labels[i]]));
        return (labels, inertia);
    }

    private static double Silhouette(double[][] points, int[] labels, int k)
    {
        int n = points.Length;
        double total = 0;
        for (int i = 0; i < n; i++)
        {
            var own = Enumerable.Range(0, n).Where(j => j != i && labels[j] == labels[i]).ToList();
            if (own.Count == 0) continue; // singleton contributes 0
            double a = own.Average(j => Distance(points[i], points[j]));
            double b = double.MaxValue;
            for (int c = 0; c < k; c++)
            {
                if (c == labels[i]) continue;
                var other = Enumerable.Range(0, n).Where(j => labels[j] == c).ToList();
                if (other.Count > 0) b = Math.Min(b, other.Average(j => Distance(points[i], points[j])));
            }
            if (b == double.MaxValue) continue;
            double m = Math.Max(a, b);
            total += m < 1e-12 ? 0 : (b - a) / m;
        }
        return total / n;
    }

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 2 — Collaborative filtering + weak topic groups
    // ════════════════════════════════════════════════════════════════════

    /// <summary>E[s][q] = 1 wrong (or unanswered), 0 correct, null when the student did not take that quiz.</summary>
    private static Dictionary<int, double?[]> BuildErrorMatrix(List<StudentData> pop, List<Column> columns)
    {
        var e = new Dictionary<int, double?[]>();
        foreach (var s in pop)
        {
            var row = new double?[columns.Count];
            var byQuiz = s.Attempts.GroupBy(a => a.QuizId).ToDictionary(g => g.Key, g => g.Last());
            for (int c = 0; c < columns.Count; c++)
            {
                if (!byQuiz.TryGetValue(columns[c].Quiz.Id, out var att)) continue;
                att.Answers.TryGetValue(columns[c].Index, out var ans);
                row[c] = ans == columns[c].Question.CorrectAnswer ? 0 : 1;
            }
            e[s.Id] = row;
        }
        return e;
    }

    private static double[] ColumnErrorRates(Dictionary<int, double?[]> e, int m)
    {
        var rates = new double[m];
        for (int c = 0; c < m; c++)
        {
            var vals = e.Values.Where(r => r[c].HasValue).Select(r => r[c]!.Value).ToList();
            rates[c] = vals.Count == 0 ? 0 : vals.Average();
        }
        return rates;
    }

    /// <summary>Cosine similarity on the questions both students answered.</summary>
    private static double Cosine(double?[] a, double?[] b)
    {
        double dot = 0, na = 0, nb = 0;
        int common = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].HasValue || !b[i].HasValue) continue;
            common++;
            dot += a[i]!.Value * b[i]!.Value;
            na += a[i]!.Value * a[i]!.Value;
            nb += b[i]!.Value * b[i]!.Value;
        }
        if (common == 0) return 0;
        if (na == 0 && nb == 0) return 1;   // both answered every shared question correctly
        if (na == 0 || nb == 0) return 0;
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    private List<PersonalRecommendation> RunCollaborativeFiltering(List<StudentData> pop, List<Column> columns,
        Dictionary<int, double?[]> e, double[] classErr, ReportText text)
    {
        var result = new List<PersonalRecommendation>();
        var takers = pop.Where(s => s.Attempts.Any()).ToList();

        foreach (var s in takers)
        {
            var neighbours = takers.Where(t => t.Id != s.Id)
                .Select(t => (t, sim: Cosine(e[s.Id], e[t.Id])))
                .Where(x => x.sim > 0)
                .OrderByDescending(x => x.sim).ThenBy(x => x.t.Name)
                .Take(5).ToList();

            var candidates = new List<RecommendedItem>();
            for (int c = 0; c < columns.Count; c++)
            {
                // Neighbour-weighted error estimate for this question.
                double wSum = 0, eSum = 0;
                foreach (var (t, sim) in neighbours)
                {
                    var v = e[t.Id][c];
                    if (v.HasValue) { wSum += sim; eSum += sim * v.Value; }
                }
                double? cfEst = wSum > 0 ? eSum / wSum : null;
                var personal = e[s.Id][c];

                double score;
                bool predicted = false;
                double personalErr;
                if (personal.HasValue)
                {
                    if (personal.Value < 1) continue;          // answered correctly
                    personalErr = 1;
                    score = 0.5 + 0.3 * (cfEst ?? classErr[c]) + 0.2 * classErr[c];
                }
                else
                {
                    personalErr = cfEst ?? classErr[c];
                    if (personalErr < 0.5) continue;           // likely fine on this one
                    predicted = true;
                    score = 0.9 * (0.6 * personalErr + 0.4 * classErr[c]); // prefer observed errors
                }

                candidates.Add(new RecommendedItem
                {
                    QuizId = columns[c].Quiz.Id, QuizTitle = columns[c].Quiz.Title, QuestionIndex = columns[c].Index,
                    QuestionText = columns[c].Question.Text, CorrectAnswer = columns[c].Question.CorrectAnswer,
                    PersonalError = R2(personalErr), IsPredicted = predicted,
                    ClassErrorRate = R1(classErr[c] * 100), Score = R2(score)
                });
            }

            var items = candidates.OrderByDescending(i => i.Score).ThenByDescending(i => i.ClassErrorRate).Take(3).ToList();
            result.Add(new PersonalRecommendation
            {
                StudentId = s.Id,
                StudentName = s.Name,
                Items = items,
                SimilarStudents = neighbours.Where(x => x.sim >= 0.5).Take(3).Select(x => x.t.Name).ToList(),
                Summary = items.Count == 0
                    ? text["RecSummary_NoErrors"]
                    : items.All(i => i.IsPredicted)
                        ? text["RecSummary_Predicted", items.Count]
                        : text["RecSummary_Observed", items.Count, items.Count(i => i.ClassErrorRate >= 40)]
            });
        }
        return result.OrderByDescending(r => r.Items.Count).ThenBy(r => r.StudentName).ToList();
    }

    private static List<WeakTopicGroup> FindWeakTopicGroups(List<StudentData> pop, List<Column> columns,
        Dictionary<int, double?[]> e, double[] classErr, List<QuizAttempt> attempts)
    {
        var groups = new List<WeakTopicGroup>();
        for (int c = 0; c < columns.Count; c++)
        {
            if (classErr[c] < WeakTopicErrorRate) continue;
            var wrong = pop.Where(s => e[s.Id][c] == 1).ToList();
            if (wrong.Count == 0) continue;
            var col = columns[c];
            var mostCommon = attempts.Where(a => a.QuizId == col.Quiz.Id && wrong.Any(w => w.Id == a.StudentId))
                .Select(a => a.Answers.GetValueOrDefault(col.Index) ?? "")
                .Where(ans => ans != "" && ans != col.Question.CorrectAnswer)
                .GroupBy(ans => ans).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "—";
            groups.Add(new WeakTopicGroup
            {
                QuizId = col.Quiz.Id, QuizTitle = col.Quiz.Title, QuestionIndex = col.Index,
                QuestionText = col.Question.Text, CorrectAnswer = col.Question.CorrectAnswer,
                ClassErrorRate = R1(classErr[c] * 100), MostCommonWrongAnswer = mostCommon,
                StudentIds = wrong.Select(w => w.Id).ToList(), StudentNames = wrong.Select(w => w.Name).ToList()
            });
        }
        return groups.OrderByDescending(g => g.ClassErrorRate).ToList();
    }

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 3 — Predictive grade model (Holt's linear trend / double exponential smoothing)
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Level smoothing: weight of the newest score against the projected level.</summary>
    public const double HoltAlpha = 0.5;
    /// <summary>Trend smoothing: weight of the newest level change against the previous trend.</summary>
    public const double HoltBeta = 0.3;

    private List<StudentPrediction> RunPredictions(List<StudentData> pop, double classStd)
    {
        var list = new List<StudentPrediction>();
        foreach (var s in pop.Where(s => s.Attempts.Any()))
        {
            var scores = s.Scores;
            var (pred, level, trend) = PredictNext(scores);
            // One attempt says nothing about spread, so the class spread is used instead.
            double sigma = scores.Count >= 2 ? StdDev(scores) : classStd;
            double margin = sigma * 1.2 + (1 - s.Part) * 10;
            list.Add(new StudentPrediction
            {
                StudentId = s.Id, StudentName = s.Name,
                PredictedScore = R1(pred),
                LowerBound = R1(Clamp(pred - margin, 0, 100)),
                UpperBound = R1(Clamp(pred + margin, 0, 100)),
                ConfidencePct = R1(Clamp(100 - margin * 1.5, 0, 100)),
                Trend = trend > 2 ? ScoreTrend.Improving : trend < -2 ? ScoreTrend.Declining : ScoreTrend.Stable,
                Level = R1(level), TrendPerQuiz = R2(trend),
                AttemptCount = scores.Count, LastScore = R1(scores[^1])
            });
        }
        return list.OrderBy(p => p.PredictedScore).ToList();
    }

    /// <summary>
    /// Holt's linear trend: level ℓ and trend b are smoothed separately, and the one-step forecast is ℓ + φ·b.
    /// Unlike moving averages it does not lag a steady trend (60, 65, 70, 75 → ℓ = 75, b = 5).
    /// φ = min(1, n/5) damps the trend for students with few attempts.
    /// </summary>
    private static (double pred, double level, double trend) PredictNext(List<double> scores)
    {
        int n = scores.Count;
        double level = scores[0];
        double trend = n >= 2 ? scores[1] - scores[0] : 0;   // standard initialisation
        for (int t = 1; t < n; t++)
        {
            double previousLevel = level;
            level = HoltAlpha * scores[t] + (1 - HoltAlpha) * (level + trend);
            trend = HoltBeta * (level - previousLevel) + (1 - HoltBeta) * trend;
        }
        double damp = Math.Min(1.0, n / 5.0);
        return (Clamp(level + damp * trend, 0, 100), level, trend);
    }

    /// <summary>Back-test: predict each student's latest score from the earlier ones.</summary>
    private static double? BacktestMae(List<StudentData> pop)
    {
        var errs = pop.Where(s => s.Attempts.Count >= 2).Select(s =>
        {
            var sc = s.Scores;
            return Math.Abs(PredictNext(sc.Take(sc.Count - 1).ToList()).pred - sc[^1]);
        }).ToList();
        return errs.Count == 0 ? null : R1(errs.Average());
    }

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 4 — Anomaly detection
    // ════════════════════════════════════════════════════════════════════

    private List<AnomalyAlert> DetectAnomalies(List<StudentData> pop, List<Quiz> quizzes, List<QuizAttempt> attempts, DateTime at, ReportText t)
    {
        var alerts = new List<AnomalyAlert>();
        var quizById = quizzes.ToDictionary(q => q.Id);
        var quizStats = attempts.GroupBy(a => a.QuizId).ToDictionary(g => g.Key, g =>
        {
            var p = g.Select(a => a.Percentage).ToList();
            return (mean: Mean(p), std: StdDev(p));
        });
        double classMean = Mean(attempts.Select(a => a.Percentage).ToList());
        var names = pop.ToDictionary(s => s.Id, s => s.Name);

        foreach (var s in pop)
        {
            // TooFast — under 0.3 min per question.
            foreach (var a in s.Attempts)
            {
                if (a.SubmittedAt <= a.StartedAt) continue;
                double perQ = a.TimeSpentMinutes / a.TotalQuestions;
                if (perQ >= 0.3) continue;
                alerts.Add(Alert(s, AnomalyType.TooFast, perQ < 0.3 * 0.4 ? AnomalySeverity.High : AnomalySeverity.Medium,
                    t["Anomaly_TooFast", TimeSpent(a, t), (perQ * 60).ToString("0", CultureInfo.InvariantCulture)],
                    quizById[a.QuizId].Title));
            }

            // SuddenDrop — compared with the previous attempt.
            for (int i = 1; i < s.Attempts.Count; i++)
            {
                var prev = s.Attempts[i - 1];
                var cur = s.Attempts[i];
                double drop = prev.Percentage - cur.Percentage;
                double threshold = Math.Max(20, 1.8 * quizStats[cur.QuizId].std);
                if (drop <= threshold) continue;
                alerts.Add(Alert(s, AnomalyType.SuddenDrop, drop > 35 ? AnomalySeverity.High : AnomalySeverity.Medium,
                    t["Anomaly_SuddenDrop", F(prev.Percentage), F(cur.Percentage), F(drop), F(threshold)],
                    quizById[cur.QuizId].Title));
            }

            // SuddenSpike — far above the quiz mean while the student's history is weak.
            foreach (var a in s.Attempts)
            {
                var others = s.Attempts.Where(x => !ReferenceEquals(x, a)).Select(x => x.Percentage).ToList();
                var (mean, std) = quizStats[a.QuizId];
                if (others.Count == 0 || std < 1e-9) continue;
                double z = (a.Percentage - mean) / std;
                double hist = Mean(others);
                if (z <= 2.5 || hist >= classMean - 10) continue;
                alerts.Add(Alert(s, AnomalyType.SuddenSpike, z >= 3.5 ? AnomalySeverity.High : AnomalySeverity.Medium,
                    t["Anomaly_SuddenSpike", F(a.Percentage), z.ToString("0.0", CultureInfo.InvariantCulture), F(hist)],
                    quizById[a.QuizId].Title));
            }

            // LowParticipation — under 50% of eligible quizzes.
            if (s.Part < 0.5)
            {
                var attempted = s.Attempts.Select(a => a.QuizId).ToHashSet();
                var missed = quizzes.Where(q => q.EndDate < at && !attempted.Contains(q.Id)).Select(q => q.Title).ToList();
                alerts.Add(Alert(s, AnomalyType.LowParticipation, s.Part < 0.25 ? AnomalySeverity.High : AnomalySeverity.Medium,
                    t["Anomaly_LowParticipation", s.Attempts.Count, s.Eligible, F(s.Part * 100)],
                    missed.Count == 0 ? "—" : t.Join(missed.Take(3))));
            }
        }

        // AnswerSimilarity — identical uncommon wrong answers (Jaccard ≥ 0.75) within the same quiz.
        foreach (var quizGroup in attempts.GroupBy(a => a.QuizId))
        {
            var quiz = quizById[quizGroup.Key];
            var list = quizGroup.Where(a => names.ContainsKey(a.StudentId)).ToList();

            // A wrong choice that most wrong answerers share is a common misconception, not evidence of copying.
            var common = new HashSet<string>();
            for (int q = 0; q < quiz.Questions.Count; q++)
            {
                var wrongPicks = list.Select(a => a.Answers.GetValueOrDefault(q) ?? "")
                    .Where(ans => ans != "" && ans != quiz.Questions[q].CorrectAnswer).ToList();
                foreach (var g in wrongPicks.GroupBy(x => x))
                    if (g.Count() >= 3 && g.Count() >= wrongPicks.Count * 0.5) common.Add($"{q}|{g.Key}");
            }

            var sets = list.Select(a => (a, set: a.Answers
                    .Where(kv => kv.Key < quiz.Questions.Count && !string.IsNullOrEmpty(kv.Value) && kv.Value != quiz.Questions[kv.Key].CorrectAnswer)
                    .Select(kv => $"{kv.Key}|{kv.Value}").Where(x => !common.Contains(x)).ToHashSet()))
                .Where(x => x.set.Count >= 2).ToList();

            var parent = Enumerable.Range(0, sets.Count).ToArray();
            int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
            var bestJ = new double[sets.Count];
            for (int i = 0; i < sets.Count; i++)
                for (int j = i + 1; j < sets.Count; j++)
                {
                    double inter = sets[i].set.Intersect(sets[j].set).Count();
                    double jac = inter / sets[i].set.Union(sets[j].set).Count();
                    if (jac < 0.75) continue;
                    parent[Find(i)] = Find(j);
                    bestJ[i] = Math.Max(bestJ[i], jac);
                    bestJ[j] = Math.Max(bestJ[j], jac);
                }

            foreach (var grp in Enumerable.Range(0, sets.Count).GroupBy(Find).Where(g => g.Count() >= 2))
            {
                var members = grp.ToList();
                var times = members.Select(i => sets[i].a.SubmittedAt).ToList();
                bool closeInTime = (times.Max() - times.Min()).TotalMinutes <= 20;
                foreach (var i in members)
                {
                    var peers = members.Where(m => m != i).Select(m => names[sets[m].a.StudentId]);
                    var s = pop.First(p => p.Id == sets[i].a.StudentId);
                    alerts.Add(Alert(s, AnomalyType.AnswerSimilarity, closeInTime ? AnomalySeverity.High : AnomalySeverity.Medium,
                        t[closeInTime ? "Anomaly_SimilarityCloseInTime" : "Anomaly_Similarity",
                            bestJ[i].ToString("0.00", CultureInfo.InvariantCulture), t.Join(peers)],
                        quiz.Title));
                }
            }
        }

        return alerts.OrderByDescending(a => a.Severity).ThenBy(a => a.Type).ThenBy(a => a.StudentName).ToList();
    }

    /// <summary>Seconds under a minute, otherwise minutes to one decimal.</summary>
    private static string TimeSpent(QuizAttempt a, ReportText t) => a.TimeSpentMinutes < 1
        ? t["Duration_Seconds", (int)(a.SubmittedAt - a.StartedAt).TotalSeconds]
        : t["Duration_Minutes", F(Math.Round(a.TimeSpentMinutes, 1))];

    private static AnomalyAlert Alert(StudentData s, AnomalyType type, AnomalySeverity sev, string desc, string quiz) =>
        new() { StudentId = s.Id, StudentName = s.Name, Type = type, Severity = sev, Description = desc, QuizTitle = quiz };

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 5 — IRT Rasch 1PL
    // ════════════════════════════════════════════════════════════════════

    private List<StudentAbility> RunRasch(List<StudentData> pop, List<Column> columns, Dictionary<int, double?[]> e, ReportText t)
    {
        // b_j = logit(p_j) with p_j = proportion who answered the question WRONG, so harder questions get a higher b.
        var b = new double?[columns.Count];
        for (int c = 0; c < columns.Count; c++)
        {
            var vals = pop.Select(s => e[s.Id][c]).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (vals.Count == 0) continue;
            double p = Clamp(vals.Average(), 0.01, 0.99);
            b[c] = Math.Log(p / (1 - p));
        }

        var list = new List<StudentAbility>();
        foreach (var s in pop)
        {
            var contributions = new List<double>();
            for (int c = 0; c < columns.Count; c++)
            {
                var v = e[s.Id][c];
                if (!v.HasValue || !b[c].HasValue) continue;
                contributions.Add(v.Value == 0 ? b[c]!.Value + 1.0 : b[c]!.Value - 1.0);
            }
            if (contributions.Count == 0) continue;
            double theta = contributions.Average();
            double pct = Clamp((theta + 3) / 6 * 100, 0, 100);
            var tier = pct >= 75 ? AbilityTier.Advanced : pct >= 50 ? AbilityTier.AboveAverage
                : pct >= 25 ? AbilityTier.Average : AbilityTier.Beginner;
            list.Add(new StudentAbility
            {
                StudentId = s.Id, StudentName = s.Name, Theta = R2(theta), AbilityPercentile = R1(pct),
                Tier = tier,
                RecommendedDifficulty = t[$"Difficulty_{tier}"] + $" (b ≈ {Bidi.Ltr(theta.ToString("0.0", CultureInfo.InvariantCulture))})",
                QuestionsAnswered = contributions.Count
            });
        }
        return list.OrderByDescending(a => a.Theta).ToList();
    }

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 7 — Topic mastery matrix
    // ════════════════════════════════════════════════════════════════════

    private static TopicMasteryMatrix BuildMastery(List<StudentData> pop, List<Quiz> quizzes, List<QuizAttempt> attempts)
    {
        var cols = quizzes.Where(q => attempts.Any(a => a.QuizId == q.Id)).ToList();
        var matrix = pop.Select(s => cols.Select(q =>
        {
            var a = s.Attempts.LastOrDefault(x => x.QuizId == q.Id);
            return a == null ? (double?)null : R1((double)a.Score / a.TotalQuestions * 100);
        }).ToArray()).ToArray();

        return new TopicMasteryMatrix
        {
            StudentIds = pop.Select(s => s.Id).ToArray(),
            StudentNames = pop.Select(s => s.Name).ToArray(),
            QuizTitles = cols.Select(q => q.Title).ToArray(),
            Matrix = matrix,
            ClassAvgPerQuiz = cols.Select((_, j) =>
            {
                var vals = matrix.Where(r => r[j].HasValue).Select(r => r[j]!.Value).ToList();
                return vals.Count == 0 ? (double?)null : R1(vals.Average());
            }).ToArray()
        };
    }

    // ════════════════════════════════════════════════════════════════════
    // Algorithm 6 — Key indicators + report text
    // ════════════════════════════════════════════════════════════════════

    private static KeyIndicators ComputeIndicators(List<StudentData> pop, List<Quiz> quizzes, List<QuizAttempt> attempts,
        List<StudentPrediction> predictions, double classStd)
    {
        var quizAvgs = quizzes.Where(q => attempts.Any(a => a.QuizId == q.Id))
            .Select(q => Mean(attempts.Where(a => a.QuizId == q.Id).Select(a => a.Percentage).ToList())).ToList();
        double classAvg = Mean(attempts.Select(a => a.Percentage).ToList());
        double participation = Mean(pop.Select(s => s.Part).ToList()) * 100;
        double stability = Clamp(100 - classStd * 2, 0, 100);
        double confidence = predictions.Any() ? predictions.Average(p => p.ConfidencePct) : 50;

        return new KeyIndicators
        {
            ParticipationWeightedAverage = R1(Mean(pop.Select(s => s.PwAvg).ToList())),
            StandardDeviation = R1(classStd),
            LearningVelocity = R2(quizAvgs.Count >= 2 ? Slope(quizAvgs) : 0),
            PerformanceImprovementRate = R1(quizAvgs.Count >= 2 && quizAvgs[0] > 0 ? (quizAvgs[^1] - quizAvgs[0]) / quizAvgs[0] * 100 : 0),
            AtRiskCount = pop.Count(s => s.PwAvg < AtRiskThreshold),
            ExcellentCount = pop.Count(s => s.PwAvg >= ExcellentThreshold),
            PredictedNextQuizAverage = R1(predictions.Any() ? predictions.Average(p => p.PredictedScore) : classAvg),
            ModelAccuracyMAE = BacktestMae(pop),
            ClassAverage = R1(classAvg),
            ParticipationRate = R1(participation),
            ClassHealthScore = R1(classAvg * 0.40 + participation * 0.25 + stability * 0.20 + confidence * 0.15)
        };
    }

    private static List<ReportSection> GenerateReport(AIAnalyticsReport r, List<StudentData> pop, List<Column> columns,
        double[] classErr, ReportText t)
    {
        var ind = r.Indicators;
        int n = pop.Count;
        string trend = t[ind.LearningVelocity > 1 ? "Trend_Up" : ind.LearningVelocity < -1 ? "Trend_Down" : "Trend_Flat"];
        int high = r.Anomalies.Count(a => a.Severity == AnomalySeverity.High);
        double cv = ind.ClassAverage > 0 ? ind.StandardDeviation / ind.ClassAverage : 0;
        string heterogeneity = t[cv < 0.15 ? "Hetero_Low" : cv <= 0.30 ? "Hetero_Mid" : "Hetero_High"];
        var atRisk = pop.Where(s => s.PwAvg < AtRiskThreshold).OrderBy(s => s.PwAvg).ToList();
        var lowPart = pop.Where(s => s.Part < 0.5).ToList();
        var declining = r.Predictions.Where(p => p.Trend == ScoreTrend.Declining).ToList();
        var improving = r.Predictions.Count(p => p.Trend == ScoreTrend.Improving);
        var advanced = r.Abilities.Where(a => a.Tier == AbilityTier.Advanced).ToList();
        string chsLabel = t[ind.ClassHealthScore >= 80 ? "Health_Excellent" : ind.ClassHealthScore >= 65 ? "Health_Good"
            : ind.ClassHealthScore >= 50 ? "Health_Fair" : "Health_NeedsAction"];

        var sections = new List<ReportSection>();

        // 1. Executive summary
        sections.Add(new ReportSection
        {
            Title = t["Sec_Summary"],
            Paragraphs =
            {
                t["Summary_Overview", r.CourseTitle, n, r.QuizCount, r.AttemptCount,
                    F(ind.ParticipationWeightedAverage), F(ind.ClassAverage), F(ind.StandardDeviation), F(ind.ParticipationRate)],
                t["Summary_Trend", trend, Signed(ind.LearningVelocity), r.Anomalies.Count, high, F(ind.ClassHealthScore), chsLabel]
            }
        });

        // 2. Strengths
        var strengths = new ReportSection { Title = t["Sec_Strengths"] };
        strengths.Bullets.Add(t["Str_Excellent", ind.ExcellentCount, ExcellentThreshold, F(Pct(ind.ExcellentCount, n))]);
        var top = r.Clusters.Where(c => c.Cluster == ClusterGroup.Excellent).ToList();
        if (top.Any())
            strengths.Bullets.Add(t["Str_TopCluster", top.Count, F(top.Average(c => c.AvgScore)), F(top.Average(c => c.ParticipationRate))]);
        if (columns.Count > 0)
        {
            int easiest = Enumerable.Range(0, columns.Count).OrderBy(c => classErr[c]).First();
            strengths.Bullets.Add(t["Str_Easiest", Short(columns[easiest].Question.Text), columns[easiest].Quiz.Title, F((1 - classErr[easiest]) * 100)]);
        }
        if (improving > 0) strengths.Bullets.Add(t["Str_Improving", improving]);
        if (advanced.Any()) strengths.Bullets.Add(t["Str_Advanced", advanced.Count]);
        sections.Add(strengths);

        // 3. Weaknesses
        var weak = new ReportSection { Title = t["Sec_Weaknesses"] };
        weak.Bullets.Add(atRisk.Count == 0
            ? t["Weak_NoAtRisk"]
            : t["Weak_AtRisk", atRisk.Count, AtRiskThreshold, t.Names(atRisk.Select(s => s.Name))]);
        if (r.WeakTopicGroups.Any())
        {
            var w = r.WeakTopicGroups[0];
            weak.Bullets.Add(t["Weak_Topic", Short(w.QuestionText), w.QuizTitle, F(w.ClassErrorRate), w.MostCommonWrongAnswer]);
            weak.Bullets.Add(t["Weak_TopicCount", WeakTopicErrorRate * 100, r.WeakTopicGroups.Count]);
        }
        weak.Bullets.Add(t["Weak_Hetero", heterogeneity, cv.ToString("0.00", CultureInfo.InvariantCulture)]);
        if (lowPart.Any()) weak.Bullets.Add(t["Weak_LowPart", lowPart.Count]);
        sections.Add(weak);

        // 4. Recommendations (prioritised)
        var recs = new ReportSection { Title = t["Sec_Recommendations"] };
        if (high > 0)
            recs.Bullets.Add(t["Rec_Anomalies", high]);
        if (atRisk.Any())
            recs.Bullets.Add(t["Rec_AtRisk", t.Names(atRisk.Take(3).Select(s => s.Name))]);
        if (r.WeakTopicGroups.Any())
            recs.Bullets.Add(t["Rec_WeakTopic", Short(r.WeakTopicGroups[0].QuestionText), r.WeakTopicGroups[0].MostCommonWrongAnswer, r.WeakTopicGroups[0].StudentIds.Count]);
        if (lowPart.Any())
            recs.Bullets.Add(t["Rec_LowPart", lowPart.Count]);
        if (declining.Any())
            recs.Bullets.Add(t["Rec_Declining", declining.Count, t.Names(declining.Take(3).Select(p => p.StudentName))]);
        if (advanced.Any())
            recs.Bullets.Add(t["Rec_Advanced", advanced.Count]);
        recs.Bullets.Add(t["Rec_Share"]);
        sections.Add(recs);

        // 5. Forecast
        var forecastDiff = ind.PredictedNextQuizAverage - ind.ClassAverage;
        var forecast = new ReportSection { Title = t["Sec_Forecast"] };
        forecast.Paragraphs.Add(t["Fc_Next", F(ind.PredictedNextQuizAverage)] +
            (Math.Abs(forecastDiff) < 2 ? t["Fc_Near"] : forecastDiff > 0 ? t["Fc_Up", F(forecastDiff)] : t["Fc_Down", F(-forecastDiff)]));
        forecast.Bullets.Add(t["Fc_Trend", trend]);
        forecast.Bullets.Add(t["Fc_AtRisk", AtRiskThreshold, r.Predictions.Count(p => p.PredictedScore < AtRiskThreshold)]);
        forecast.Bullets.Add(ind.ModelAccuracyMAE.HasValue
            ? t["Fc_Mae", F(ind.ModelAccuracyMAE.Value)]
            : t["Fc_NoMae"]);
        sections.Add(forecast);

        return sections;
    }

    // ════════════════════════════════════════════════════════════════════
    // Math helpers
    // ════════════════════════════════════════════════════════════════════

    private static double Mean(IReadOnlyCollection<double> v) => v.Count == 0 ? 0 : v.Average();

    /// <summary>Population standard deviation.</summary>
    private static double StdDev(IReadOnlyCollection<double> v)
    {
        if (v.Count < 2) return 0;
        double m = v.Average();
        return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / v.Count);
    }

    /// <summary>Least-squares slope of values against their index 0..n-1.</summary>
    private static double Slope(IReadOnlyList<double> y)
    {
        int n = y.Count;
        if (n < 2) return 0;
        double xm = (n - 1) / 2.0, ym = y.Average(), num = 0, den = 0;
        for (int i = 0; i < n; i++) { num += (i - xm) * (y[i] - ym); den += (i - xm) * (i - xm); }
        return den == 0 ? 0 : num / den;
    }

    private static double Distance2(double[] a, double[] b) { double s = 0; for (int i = 0; i < a.Length; i++) s += (a[i] - b[i]) * (a[i] - b[i]); return s; }
    private static double Distance(double[] a, double[] b) => Math.Sqrt(Distance2(a, b));
    private static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));
    private static double Pct(int part, int total) => total == 0 ? 0 : part * 100.0 / total;
    private static double R1(double v) => Math.Round(v, 1);
    private static double R2(double v) => Math.Round(v, 2);
    private static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    private static string Signed(double v) => v.ToString("+0.0;-0.0;0", CultureInfo.InvariantCulture);
    private static string Short(string s) => s.Length <= 60 ? s : s[..57] + "...";
}
