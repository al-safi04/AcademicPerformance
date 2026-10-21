using AcademicPerformance.Domain.Entities;
using AcademicPerformance.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AcademicPerformance.Infrastructure.Persistence;

/// <summary>
/// Demo data for the whole platform. Everything here must be deterministic: dates are fixed and the
/// "random" choices (who attempted, which answers were wrong, timings) are derived from ids, so
/// building the model twice yields identical seed rows and EF never sees a pending model change.
/// </summary>
internal static class SeedData
{
    private record FileSeed(string Name, FileType Type, string Description, DateTime UploadedAt, string Content);
    private record QuestionSeed(string Text, string[] Options, int Correct);
    /// <param name="Difficulty">Question indices from hardest to easiest; wrong answers are drawn from the front.</param>
    private record QuizSeed(string Title, int[] Difficulty, QuestionSeed[] Questions);
    private record CourseSeed(int Id, string Title, string Code, int TeacherId, string Icon, string Color,
                              int[] Students, FileSeed[] Files, QuizSeed[] Quizzes);

    private const int StudentIdBase = 100; // s001 => Id 101
    private static readonly DateTime AccountsCreated = new(2026, 9, 1, 8, 0, 0);
    private static readonly DateTime Enrolled = new(2026, 9, 1, 10, 0, 0);
    private static readonly DateTime Quiz1Start = new(2026, 10, 13, 9, 0, 0);   // expired window
    private static readonly DateTime Quiz1End = new(2026, 10, 17, 23, 59, 0);
    private static readonly DateTime Quiz2Start = new(2026, 10, 19, 9, 0, 0);   // active window
    private static readonly DateTime Quiz2End = new(2026, 10, 25, 23, 59, 0);

    // Correct-answer counts handed out in order to the students who attempted an expired quiz.
    private static readonly int[] ScorePattern = { 5, 4, 3, 4, 2, 5, 3, 4, 4, 3, 5, 2, 4, 3, 4 };
    // Quiz 2 score = quiz 1 score + delta (clamped to 0–5): mostly small moves, one sharp drop for the anomaly detector.
    private static readonly int[] DeltaPattern = { 1, 0, -1, 1, 0, 1, -1, 0, 1, -3, 0, 1, 0, 2 };
    private const int Quiz2AttemptIdBase = 1001; // clear of attempts created through the app (ids 71+)
    private const string AcademicYear = "2026/2027";

    public static void Apply(ModelBuilder b, string passwordHash)
    {
        // ── Users ──
        var users = new List<AppUser>
        {
            new() { Id = 1, Name = "مدير النظام", Username = "admin", Role = UserRole.Admin },
            new() { Id = 2, Name = "د. أحمد المعلم", Username = "teacher", Role = UserRole.Teacher },
            new() { Id = 3, Name = "سارة الطالبة", Username = "student", Role = UserRole.Student },
            new() { Id = 4, Name = "د. سامي عبدالله الحربي", Username = "teacher2", Role = UserRole.Teacher },
            new() { Id = 5, Name = "د. أحمد ناصر العمري", Username = "teacher3", Role = UserRole.Teacher },
            new() { Id = 6, Name = "د. منى خالد الزهراني", Username = "teacher4", Role = UserRole.Teacher },
        };
        users.AddRange(StudentNames.Select((name, i) => new AppUser
        {
            Id = StudentIdBase + i + 1, Name = name, Username = $"s{i + 1:000}", Role = UserRole.Student
        }));
        foreach (var u in users)
        {
            u.Password = passwordHash;
            u.CreatedAt = u.Id <= 3 ? new DateTime(2026, 1, 1) : AccountsCreated;
        }
        b.Entity<AppUser>().HasData(users);

        // ── Courses ──
        b.Entity<CourseModel>().HasData(Courses.Select(c => new CourseModel
        {
            Id = c.Id, Title = c.Title, Code = c.Code, TeacherId = c.TeacherId,
            Icon = c.Icon, Color = c.Color, CreatedAt = c.Id <= 2 ? new DateTime(2026, 1, 1) : AccountsCreated
        }));

        // ── Enrollments (the demo "student" account keeps its original two courses) ──
        var enrollments = new List<StudentCourse>
        {
            new() { StudentId = 3, CourseId = 1, EnrolledAt = new DateTime(2026, 1, 1) },
            new() { StudentId = 3, CourseId = 2, EnrolledAt = new DateTime(2026, 1, 1) },
        };
        foreach (var c in Courses)
            enrollments.AddRange(c.Students.Select(n => new StudentCourse { StudentId = StudentIdBase + n, CourseId = c.Id, EnrolledAt = Enrolled }));
        b.Entity<StudentCourse>().HasData(enrollments);

        // ── Files ──
        int fileId = 1;
        var files = new List<CourseFile>();
        foreach (var c in Courses)
            foreach (var f in c.Files)
                files.Add(new CourseFile
                {
                    Id = fileId++, CourseId = c.Id, Name = f.Name, Type = f.Type, Description = f.Description,
                    Content = f.Content.Replace("\r\n", "\n").Trim(), UploadedBy = c.TeacherId, UploadedAt = f.UploadedAt
                });
        b.Entity<CourseFile>().HasData(files);

        // ── Quizzes & attempts ──
        int quizId = 1, attemptId = 1, quiz2AttemptId = Quiz2AttemptIdBase;
        var quizzes = new List<Quiz>();
        var attempts = new List<QuizAttempt>();
        foreach (var c in Courses)
        {
            for (int k = 0; k < c.Quizzes.Length; k++)
            {
                var qs = c.Quizzes[k];
                bool expired = k == 0;
                var quiz = new Quiz
                {
                    Id = quizId++, CourseId = c.Id, Title = qs.Title, CreatedById = c.TeacherId,
                    StartDate = expired ? Quiz1Start : Quiz2Start,
                    EndDate = expired ? Quiz1End : Quiz2End,
                    DurationMinutes = 20,
                    CreatedAt = (expired ? Quiz1Start : Quiz2Start).AddDays(-3),
                    ResultsPublished = expired,
                    Questions = qs.Questions.Select((q, i) => new QuizQuestion
                    {
                        Order = i + 1, Text = q.Text, Options = q.Options.ToList(), CorrectAnswer = q.Options[q.Correct]
                    }).ToList()
                };
                quizzes.Add(quiz);
                if (expired)
                {
                    // ~75% of the class, scores from ScorePattern, submitted over the 4-day window.
                    int takeCount = (int)Math.Round(c.Students.Length * 0.75);
                    var takers = c.Students.OrderBy(n => Mix(n, quiz.Id)).Take(takeCount).OrderBy(n => n)
                        .Select((n, i) => (n, ScorePattern[i % ScorePattern.Length])).ToList();
                    attempts.AddRange(BuildAttempts(quiz, qs, takers, Quiz1Start.Date, days: 4, ref attemptId));
                }
                else
                {
                    // Quiz 2 is still open: ~70% of the quiz-1 takers plus one student who missed quiz 1,
                    // all submitted on Oct 19–20 (before "today"). This gives two data points for trends.
                    var q1 = attempts.Where(a => a.QuizId == quiz.Id - 1).ToDictionary(a => a.StudentId - StudentIdBase, a => a.Score);
                    var returning = q1.Keys.OrderBy(n => Mix(n, quiz.Id)).Take((int)Math.Round(q1.Count * 0.7)).OrderBy(n => n).ToList();
                    var newcomer = c.Students.Where(n => !q1.ContainsKey(n)).OrderBy(n => Mix(n, quiz.Id)).Take(1);
                    var takers = returning.Select((n, i) => (n, Math.Clamp(q1[n] + DeltaPattern[i % DeltaPattern.Length], 0, 5)))
                        .Concat(newcomer.Select(n => (n, 3)))
                        .OrderBy(t => t.n).ToList();
                    var built = BuildAttempts(quiz, qs, takers, Quiz2Start.Date, days: 2, ref quiz2AttemptId);
                    StageDemoAnomalies(c.Id, quiz, qs, built);
                    attempts.AddRange(built);
                }
            }
        }
        b.Entity<Quiz>().HasData(quizzes);
        b.Entity<QuizAttempt>().HasData(attempts);

        // ── Sections: two per course, students split in half (the demo "student" goes to section 1) ──
        var sections = new List<Section>();
        var memberships = new List<StudentSection>();
        foreach (var c in Courses)
        {
            for (int k = 1; k <= 2; k++)
                sections.Add(new Section
                {
                    Id = (c.Id - 1) * 2 + k, CourseId = c.Id, TeacherId = c.TeacherId, SectionNumber = k,
                    SectionName = k == 1 ? "الشعبة الصباحية" : "الشعبة المسائية", AcademicYear = AcademicYear
                });
            int half = (c.Students.Length + 1) / 2;
            memberships.AddRange(c.Students.Select((n, i) => new StudentSection
            {
                StudentId = StudentIdBase + n, SectionId = (c.Id - 1) * 2 + (i < half ? 1 : 2), EnrolledAt = Enrolled
            }));
            if (c.Id <= 2) memberships.Add(new StudentSection { StudentId = 3, SectionId = (c.Id - 1) * 2 + 1, EnrolledAt = Enrolled });
        }
        b.Entity<Section>().HasData(sections);
        b.Entity<StudentSection>().HasData(memberships);
    }

    /// <summary>
    /// Two deliberate, clearly labelled demo cases so the anomaly tab has something to show:
    /// course 6 — an attempt finished in 45 seconds (TooFast); course 3 — two students with the same
    /// uncommon wrong answers submitted 6 minutes apart (AnswerSimilarity).
    /// </summary>
    private static void StageDemoAnomalies(int courseId, Quiz quiz, QuizSeed seed, List<QuizAttempt> built)
    {
        if (courseId == 6 && built.Count > 0)
        {
            var a = built[0];
            a.StartedAt = a.SubmittedAt - TimeSpan.FromSeconds(45);
        }
        if (courseId == 3 && built.Count >= 2)
        {
            var (first, second) = (built[0], built[1]);
            // Both miss the two hardest questions with the least popular distractor.
            var wrong = seed.Difficulty.Take(2).ToHashSet();
            foreach (var a in new[] { first, second })
            {
                a.Score = seed.Questions.Length - wrong.Count;
                a.Answers = Enumerable.Range(0, seed.Questions.Length).ToDictionary(q => q, q =>
                {
                    var qs = seed.Questions[q];
                    return wrong.Contains(q)
                        ? qs.Options[Enumerable.Range(0, qs.Options.Length).Where(o => o != qs.Correct).ElementAt(2)]
                        : qs.Options[qs.Correct];
                });
            }
            second.SubmittedAt = first.SubmittedAt.AddMinutes(6);
            second.StartedAt = second.SubmittedAt - TimeSpan.FromMinutes(9);
        }
    }

    /// <summary>One attempt per (student number, correct count), submitted between 10:00 and 20:59 over <paramref name="days"/> days.</summary>
    private static List<QuizAttempt> BuildAttempts(Quiz quiz, QuizSeed seed, List<(int n, int correct)> takers,
        DateTime windowStart, int days, ref int nextId)
    {
        var result = new List<QuizAttempt>();
        foreach (var (n, correct) in takers)
        {

            // Wrong answers fall on the hardest questions; odd-numbered students swap the top two for variety.
            var order = seed.Difficulty.ToArray();
            if (n % 2 == 1) (order[0], order[1]) = (order[1], order[0]);
            var wrong = order.Take(5 - correct).ToHashSet();

            var answers = new Dictionary<int, string>();
            for (int q = 0; q < seed.Questions.Length; q++)
            {
                var qs = seed.Questions[q];
                if (!wrong.Contains(q)) { answers[q] = qs.Options[qs.Correct]; continue; }
                var distractors = Enumerable.Range(0, qs.Options.Length).Where(o => o != qs.Correct).ToList();
                // Most students pick the same tempting distractor, a few pick another one.
                answers[q] = qs.Options[distractors[Mix(n, q + quiz.Id) % 3 == 0 ? 1 : 0]];
            }

            var submitted = windowStart
                .AddDays(Mix(n, quiz.Id + 7) % days)
                .AddHours(10 + Mix(n, quiz.Id + 13) % 11)   // 10:00–20:59, so StartedAt stays inside the window
                .AddMinutes(Mix(n, quiz.Id + 29) % 60);
            var spent = TimeSpan.FromMinutes(5 + Mix(n, quiz.Id + 41) % 10) + TimeSpan.FromSeconds(Mix(n, quiz.Id + 53) % 60);

            result.Add(new QuizAttempt
            {
                Id = nextId++, QuizId = quiz.Id, StudentId = StudentIdBase + n,
                Score = correct, TotalQuestions = seed.Questions.Length,
                StartedAt = submitted - spent, SubmittedAt = submitted, Answers = answers
            });
        }
        return result;
    }

    /// <summary>Stable integer hash (unlike string.GetHashCode, identical on every run).</summary>
    private static int Mix(int a, int b)
    {
        unchecked
        {
            int h = a * 73856093 ^ b * 19349663;
            h ^= h >> 13;
            h *= 0x5bd1e995;
            return (h ^ (h >> 15)) & 0x7fffffff;
        }
    }

    private static int[] Range(int from, int to) => Enumerable.Range(from, to - from + 1).ToArray();

    private static readonly string[] StudentNames =
    {
        "أحمد محمد الزهراني", "محمد عبدالله العتيبي", "عبدالرحمن خالد السعيد", "فيصل عمر الغامدي", "خالد ناصر الدوسري",
        "سعد علي الشهري", "يوسف إبراهيم الحربي", "عمر سالم المطيري", "تركي عبدالعزيز القحطاني", "بندر سلطان الرشيدي",
        "نورة أحمد العمري", "سارة خالد الزهراني", "ريم محمد الشمري", "هند عبدالله الحربي", "لمى سعد العتيبي",
        "منى فيصل الغامدي", "رنا عمر السعيد", "دانة ناصر المطيري", "شهد علي الدوسري", "مريم إبراهيم الشهري",
        "عبدالله سلطان العنزي", "حمد تركي البقمي", "سلطان بندر الزهراني", "فهد سعد العمري", "ماجد يوسف الشمري",
        "وليد عمر الحربي", "راشد خالد القحطاني", "جاسم محمد الرشيدي", "طارق عبدالرحمن المطيري", "زياد فيصل السعيد",
    };

    // File content conventions used by the viewer: paragraphs are separated by a blank line.
    // For .pptx files every paragraph is one slide: first line = slide title, following lines = bullet points.
    private static readonly CourseSeed[] Courses =
    {
        // ═══════════════════════ 1. Graduation research project ═══════════════════════
        new(1, "بحوث ومشروع تخرج 1", "901497", 2, "🎓", "linear-gradient(135deg,#4facfe,#00c6ff)", Range(1, 15),
            new FileSeed[]
            {
                new("منهجية البحث العلمي.pdf", FileType.PDF, "أسس البحث العلمي وخطواته في مشاريع الحاسب", new DateTime(2026, 9, 3, 10, 15, 0), """
                    البحث العلمي هو عملية منظمة تهدف إلى الإجابة عن سؤال محدد أو حل مشكلة قائمة باتباع خطوات منهجية قابلة للتكرار والتحقق. ويختلف البحث العلمي عن مجرد جمع المعلومات في كونه يبدأ بمشكلة واضحة، ويصوغ فرضيات أو أسئلة بحثية، ثم يختبرها بأدوات موضوعية قبل الوصول إلى استنتاجات مدعومة بالأدلة.

                    تبدأ خطوات البحث بتحديد المشكلة وصياغتها بدقة، إذ إن المشكلة الغامضة تقود إلى نتائج غامضة. يلي ذلك مراجعة الأدبيات السابقة لمعرفة ما توصل إليه الباحثون الآخرون، ثم تحديد أهداف البحث وأسئلته، واختيار المنهج المناسب سواء كان تجريبياً أو وصفياً أو تطويرياً، وأخيراً جمع البيانات وتحليلها ومناقشة النتائج.

                    في مشاريع علوم الحاسب يغلب استخدام المنهج التطويري الذي يجمع بين بناء نظام برمجي وتقييمه. ويُطلب من الطالب أن يوضح لماذا يُعد الحل المقترح أفضل من الحلول الموجودة، وذلك من خلال مقاييس قابلة للقياس مثل زمن الاستجابة أو دقة النتائج أو رضا المستخدمين.

                    من أهم صفات الباحث الجيد الأمانة العلمية، والدقة في نقل المعلومات، والقدرة على النقد البناء لأعمال الآخرين ولعمله الشخصي. كما يجب الالتزام بأخلاقيات البحث، كالحصول على موافقة المشاركين عند جمع البيانات منهم والمحافظة على خصوصيتهم.
                    """),
                new("نموذج مقترح المشروع.docx", FileType.Word, "قالب ومحتوى مقترح مشروع التخرج", new DateTime(2026, 9, 8, 13, 30, 0), """
                    مقترح المشروع هو الوثيقة الأولى التي يقدمها فريق التخرج للجنة الإشراف، ويهدف إلى إقناع اللجنة بأهمية المشكلة وجدوى الحل المقترح وقدرة الفريق على تنفيذه خلال الفصل الدراسي. ويجب أن يكون المقترح مختصراً وواضحاً، بحيث لا يتجاوز عادة خمس إلى ثماني صفحات.

                    يتكون المقترح من الأقسام التالية: العنوان، والملخص، وبيان المشكلة، والأهداف، ونطاق المشروع وحدوده، والدراسات السابقة باختصار، والمنهجية المقترحة، والجدول الزمني، والموارد المطلوبة، وقائمة المراجع. ويُعد قسم بيان المشكلة أهم الأقسام لأنه يبرر وجود المشروع من الأساس.

                    عند كتابة الأهداف يُنصح باستخدام معيار SMART، أي أن يكون الهدف محدداً وقابلاً للقياس وقابلاً للتحقيق وذا صلة ومحدداً بزمن. فبدلاً من كتابة «تحسين تجربة المستخدم» يُكتب «تقليل زمن إتمام عملية التسجيل إلى أقل من دقيقتين لـ 80% من المستخدمين».

                    يجب أن يوضح الجدول الزمني المراحل الرئيسية للمشروع ومخرجات كل مرحلة، ويُفضل عرضه باستخدام مخطط جانت. كما ينبغي تحديد المخاطر المتوقعة مثل تأخر الحصول على البيانات أو صعوبة تقنية معينة، مع ذكر خطة بديلة لكل منها.
                    """),
                new("مراجعة الأدبيات.pptx", FileType.PPT, "كيف تكتب مراجعة أدبيات قوية", new DateTime(2026, 9, 15, 9, 0, 0), """
                    ما هي مراجعة الأدبيات؟
                    • عرض نقدي منظم للأبحاث والأعمال السابقة المرتبطة بموضوع المشروع
                    • ليست مجرد تلخيص، بل مقارنة وتحليل
                    • تكشف الفجوة البحثية التي يسدها مشروعك

                    مصادر البحث الموثوقة
                    • قواعد البيانات العلمية: IEEE Xplore و ACM Digital Library و Scopus
                    • Google Scholar للبحث الأولي وتتبع الاستشهادات
                    • تجنب المدونات والمصادر غير المحكّمة كمراجع أساسية

                    تنظيم المراجعة
                    • التنظيم الموضوعي: تجميع الدراسات حسب الفكرة أو التقنية
                    • التنظيم الزمني: تتبع تطور الحلول عبر السنوات
                    • جدول مقارنة يوضح المزايا والعيوب لكل دراسة

                    أخطاء شائعة
                    • سرد الدراسات دون ربطها ببعضها أو بمشروعك
                    • الاعتماد على مصادر قديمة فقط
                    • عدم توضيح الفجوة البحثية في نهاية المراجعة
                    """),
                new("التوثيق والاستشهاد المرجعي.pdf", FileType.PDF, "أنماط التوثيق وتجنب الانتحال العلمي", new DateTime(2026, 9, 22, 11, 45, 0), """
                    التوثيق المرجعي هو الإشارة إلى مصادر الأفكار والمعلومات التي استعان بها الباحث في عمله، وهو ركن أساسي من أركان الأمانة العلمية. ويتيح التوثيق للقارئ الرجوع إلى المصدر الأصلي للتحقق من المعلومة أو التوسع فيها، كما يمنح أصحاب الأفكار حقهم الأدبي.

                    من أشهر أنماط التوثيق في مجال الحاسب نمط IEEE الذي يعتمد على ترقيم المراجع بأرقام بين أقواس مربعة حسب ترتيب ظهورها في النص، ونمط APA الذي يعتمد على ذكر اسم المؤلف وسنة النشر داخل النص. والمهم هو الالتزام بنمط واحد طوال الوثيقة.

                    الانتحال العلمي هو نسبة أفكار الآخرين أو نصوصهم إلى النفس دون إشارة، ويشمل النسخ الحرفي دون علامات تنصيص، وإعادة الصياغة دون ذكر المصدر، وإعادة استخدام أعمال سابقة للطالب نفسه دون إفصاح. وتستخدم الجامعات أدوات آلية لكشف التشابه مثل Turnitin.

                    يُنصح باستخدام برامج إدارة المراجع مثل Zotero أو Mendeley، إذ تتيح حفظ المراجع وتنظيمها وإدراجها تلقائياً في الوثيقة بالنمط المطلوب، مما يوفر الوقت ويقلل الأخطاء.
                    """),
            },
            new QuizSeed[]
            {
                new("اختبار منهجية البحث العلمي", new[] { 3, 1, 4, 0, 2 }, new QuestionSeed[]
                {
                    new("ما الخطوة الأولى في أي بحث علمي؟", new[] { "جمع البيانات", "تحديد المشكلة وصياغتها", "كتابة النتائج", "اختيار العنوان النهائي" }, 1),
                    new("أي منهج بحثي هو الأكثر شيوعاً في مشاريع تطوير الأنظمة البرمجية؟", new[] { "المنهج التاريخي", "المنهج الوصفي فقط", "المنهج التطويري", "المنهج الفلسفي" }, 2),
                    new("ما الهدف الرئيسي من مراجعة الأدبيات؟", new[] { "زيادة عدد الصفحات", "كشف الفجوة البحثية التي يعالجها المشروع", "نسخ حلول جاهزة", "اختيار لغة البرمجة" }, 1),
                    new("ماذا يعني الحرف M في معيار SMART لصياغة الأهداف؟", new[] { "Modern", "Measurable", "Manageable", "Minimal" }, 1),
                    new("أي مما يلي يُعد من أخلاقيات البحث عند جمع بيانات من مشاركين؟", new[] { "نشر أسمائهم مع إجاباتهم", "الحصول على موافقتهم والحفاظ على خصوصيتهم", "عدم إخبارهم بهدف الدراسة", "تعديل إجاباتهم لتوافق الفرضية" }, 1),
                }),
                new("اختبار المقترح والتوثيق", new[] { 2, 4, 0, 3, 1 }, new QuestionSeed[]
                {
                    new("ما القسم الذي يبرر وجود المشروع من الأساس في المقترح؟", new[] { "قائمة المراجع", "بيان المشكلة", "الجدول الزمني", "الملاحق" }, 1),
                    new("أي أداة تُستخدم عادة لعرض الجدول الزمني للمشروع؟", new[] { "مخطط جانت", "مخطط الدائرة", "خريطة الكارنوف", "جدول الحقيقة" }, 0),
                    new("كيف يُشار إلى المراجع داخل النص في نمط IEEE؟", new[] { "اسم المؤلف والسنة", "رقم بين أقواس مربعة", "حاشية سفلية فقط", "رابط إلكتروني" }, 1),
                    new("أي مما يلي يُعد انتحالاً علمياً؟", new[] { "الاقتباس بين علامات تنصيص مع ذكر المصدر", "إعادة صياغة فكرة مع توثيقها", "إعادة الصياغة دون ذكر المصدر", "استخدام برنامج Zotero" }, 2),
                    new("ما فائدة برامج مثل Zotero و Mendeley؟", new[] { "كشف الانتحال", "إدارة المراجع وإدراجها تلقائياً", "كتابة الكود", "تصميم الواجهات" }, 1),
                }),
            }),

        // ═══════════════════════ 2. Cloud & mobile computing ═══════════════════════
        new(2, "الحوسبة السحابية والمتنقلة", "901327", 2, "☁️", "linear-gradient(135deg,#667eea,#764ba2)", Range(5, 20),
            new FileSeed[]
            {
                new("مقدمة في الحوسبة السحابية.pdf", FileType.PDF, "تعريف الحوسبة السحابية وخصائصها الأساسية", new DateTime(2026, 9, 2, 9, 30, 0), """
                    الحوسبة السحابية هي نموذج لتقديم موارد الحوسبة مثل الخوادم والتخزين وقواعد البيانات والشبكات والبرمجيات عبر الإنترنت عند الطلب، مع الدفع مقابل الاستخدام الفعلي فقط. وبدلاً من شراء الأجهزة وصيانتها، تستأجر المؤسسات هذه الموارد من مزودين مثل Amazon Web Services و Microsoft Azure و Google Cloud.

                    حدد المعهد الوطني للمعايير والتقنية NIST خمس خصائص أساسية للحوسبة السحابية: الخدمة الذاتية عند الطلب، والوصول الواسع عبر الشبكة، وتجميع الموارد بين عدة مستأجرين، والمرونة السريعة في التوسع والتقلص، والخدمة المقاسة التي تتيح مراقبة الاستهلاك وفوترته.

                    تنقسم نماذج النشر إلى السحابة العامة التي يملكها مزود خارجي ويشترك فيها عدة عملاء، والسحابة الخاصة المخصصة لمؤسسة واحدة، والسحابة الهجينة التي تجمع بينهما، والسحابة المجتمعية التي تشترك فيها مؤسسات ذات اهتمامات متقاربة كالجهات الحكومية.

                    من أبرز فوائد الحوسبة السحابية خفض التكاليف الرأسمالية، وسرعة إطلاق الخدمات، والتوسع حسب الحاجة، والتوافر العالي عبر مراكز بيانات متعددة جغرافياً. أما أبرز تحدياتها فتشمل الاعتماد على الاتصال بالإنترنت، ومخاوف الخصوصية، وصعوبة الانتقال بين المزودين.
                    """),
                new("نماذج الخدمة السحابية.pptx", FileType.PPT, "IaaS و PaaS و SaaS بالأمثلة", new DateTime(2026, 9, 9, 10, 0, 0), """
                    نماذج تقديم الخدمة السحابية
                    • البنية التحتية كخدمة IaaS
                    • المنصة كخدمة PaaS
                    • البرمجيات كخدمة SaaS
                    • كلما صعدنا في الطبقات قلّت مسؤولية العميل

                    البنية التحتية كخدمة IaaS
                    • يستأجر العميل خوادم افتراضية وتخزيناً وشبكات
                    • العميل مسؤول عن نظام التشغيل والتطبيقات
                    • أمثلة: Amazon EC2 و Azure Virtual Machines

                    المنصة كخدمة PaaS
                    • يوفر المزود بيئة تشغيل جاهزة لنشر التطبيقات
                    • يركز المطور على الكود دون إدارة الخوادم
                    • أمثلة: Azure App Service و Google App Engine و Heroku

                    البرمجيات كخدمة SaaS
                    • تطبيقات كاملة تُستخدم عبر المتصفح
                    • لا يدير العميل أي جزء من البنية
                    • أمثلة: Microsoft 365 و Gmail و Salesforce
                    """),
                new("الحوسبة المتنقلة وتطبيقاتها.docx", FileType.Word, "خصائص البيئة المتنقلة وتحديات تطوير التطبيقات", new DateTime(2026, 9, 16, 14, 0, 0), """
                    الحوسبة المتنقلة هي القدرة على استخدام الأجهزة الحاسوبية والوصول إلى البيانات والخدمات أثناء التنقل، عبر أجهزة مثل الهواتف الذكية والأجهزة اللوحية والساعات الذكية. وقد أصبحت الهواتف الذكية الوسيلة الأولى للوصول إلى الإنترنت لدى معظم المستخدمين حول العالم.

                    تتميز البيئة المتنقلة بقيود خاصة يجب مراعاتها عند تطوير التطبيقات، أهمها محدودية عمر البطارية، وتفاوت جودة الاتصال بالشبكة وانقطاعه، وصغر حجم الشاشة، ومحدودية الذاكرة وقدرة المعالجة مقارنة بالحواسيب المكتبية. لذلك يُنصح بتصميم التطبيقات لتعمل دون اتصال قدر الإمكان ومزامنة البيانات لاحقاً.

                    توجد ثلاثة أساليب لتطوير التطبيقات المتنقلة: التطبيقات الأصلية المكتوبة بلغة المنصة مثل Kotlin لنظام أندرويد و Swift لنظام iOS، والتطبيقات متعددة المنصات مثل Flutter و .NET MAUI و React Native، وتطبيقات الويب التقدمية PWA التي تعمل في المتصفح مع قدرات قريبة من التطبيقات الأصلية.

                    تتكامل الحوسبة المتنقلة مع الحوسبة السحابية بشكل وثيق، إذ تنقل التطبيقات المهام الثقيلة كالتخزين والمعالجة إلى السحابة، وتستخدم خدمات مثل الإشعارات الفورية والمصادقة وقواعد البيانات السحابية المتزامنة، وهو ما يُعرف بالخلفية كخدمة BaaS.
                    """),
                new("الأمن في البيئات السحابية.pdf", FileType.PDF, "نموذج المسؤولية المشتركة وأفضل الممارسات", new DateTime(2026, 9, 24, 12, 0, 0), """
                    يعتمد أمن الحوسبة السحابية على مبدأ نموذج المسؤولية المشتركة، حيث يتولى المزود حماية البنية التحتية المادية ومراكز البيانات والشبكة الأساسية، بينما يتحمل العميل مسؤولية حماية بياناته وإدارة الهويات والصلاحيات وإعدادات الخدمات التي يستخدمها. وتزداد مسؤولية العميل في نموذج IaaS وتقل في نموذج SaaS.

                    تُعد الإعدادات الخاطئة السبب الأكثر شيوعاً لاختراقات البيانات في السحابة، مثل ترك حاويات التخزين متاحة للعامة أو استخدام صلاحيات واسعة غير ضرورية. لذلك يُطبق مبدأ الحد الأدنى من الصلاحيات، بحيث يحصل كل مستخدم أو خدمة على الصلاحيات اللازمة لأداء مهمته فقط.

                    يجب تشفير البيانات في حالتي السكون والنقل؛ فالتشفير أثناء النقل يتم عادة عبر بروتوكول TLS، بينما يتم تشفير البيانات المخزنة باستخدام مفاتيح تديرها خدمات متخصصة مثل AWS KMS أو Azure Key Vault. كما يُنصح بتفعيل المصادقة متعددة العوامل لجميع الحسابات الإدارية.

                    تشمل الممارسات الأمنية الأخرى المراقبة المستمرة وتسجيل الأحداث، والنسخ الاحتياطي المنتظم مع اختبار الاستعادة، وتقسيم الشبكة إلى مناطق معزولة، والالتزام بالمعايير التنظيمية مثل ISO 27001 ومتطلبات حماية البيانات الشخصية.
                    """),
                new("مراجعة الوحدة الأولى.pptx", FileType.PPT, "ملخص مراجعة قبل الاختبار", new DateTime(2026, 10, 10, 16, 0, 0), """
                    خصائص NIST الخمس
                    • الخدمة الذاتية عند الطلب
                    • الوصول الواسع عبر الشبكة
                    • تجميع الموارد والمرونة السريعة والخدمة المقاسة

                    نماذج النشر
                    • عامة: مزود خارجي وعدة عملاء
                    • خاصة: مؤسسة واحدة
                    • هجينة: مزيج من العامة والخاصة

                    نقاط مهمة للاختبار
                    • الفرق بين IaaS و PaaS و SaaS ومن يدير كل طبقة
                    • نموذج المسؤولية المشتركة
                    • قيود الأجهزة المتنقلة وأساليب تطوير تطبيقاتها
                    """),
            },
            new QuizSeed[]
            {
                new("اختبار أساسيات الحوسبة السحابية", new[] { 2, 4, 1, 0, 3 }, new QuestionSeed[]
                {
                    new("أي جهة حددت الخصائص الخمس الأساسية للحوسبة السحابية؟", new[] { "IEEE", "NIST", "W3C", "ISO" }, 1),
                    new("أي نموذج نشر تملكه وتستخدمه مؤسسة واحدة فقط؟", new[] { "السحابة العامة", "السحابة الخاصة", "السحابة المجتمعية", "السحابة الهجينة" }, 1),
                    new("في أي نموذج خدمة يكون العميل مسؤولاً عن إدارة نظام التشغيل؟", new[] { "SaaS", "PaaS", "IaaS", "جميع النماذج" }, 2),
                    new("أي مما يلي يُعد مثالاً على البرمجيات كخدمة SaaS؟", new[] { "Amazon EC2", "Microsoft 365", "Azure Virtual Machines", "Docker" }, 1),
                    new("ما المقصود بالمرونة السريعة Rapid Elasticity؟", new[] { "سرعة الإنترنت", "توسيع الموارد وتقليصها بسرعة حسب الطلب", "خفض الأسعار", "سرعة كتابة الكود" }, 1),
                }),
                new("اختبار الحوسبة المتنقلة والأمن السحابي", new[] { 0, 3, 2, 4, 1 }, new QuestionSeed[]
                {
                    new("حسب نموذج المسؤولية المشتركة، من يحمي مراكز البيانات المادية؟", new[] { "العميل", "مزود الخدمة", "المستخدم النهائي", "مطور التطبيق" }, 1),
                    new("ما السبب الأكثر شيوعاً لاختراقات البيانات في السحابة؟", new[] { "الزلازل", "الإعدادات الخاطئة", "انقطاع الكهرباء", "بطء الشبكة" }, 1),
                    new("أي إطار عمل يُستخدم لتطوير تطبيقات متعددة المنصات؟", new[] { "Flutter", "Swift فقط", "Kotlin فقط", "SQL Server" }, 0),
                    new("أي بروتوكول يُستخدم لتشفير البيانات أثناء النقل؟", new[] { "FTP", "TLS", "HTTP", "SMTP" }, 1),
                    new("ما أهم قيد يجب مراعاته عند تطوير التطبيقات المتنقلة؟", new[] { "كثرة المعالجات", "محدودية البطارية وتذبذب الاتصال", "كبر حجم الشاشة", "توفر الكهرباء الدائم" }, 1),
                }),
            }),

        // ═══════════════════════ 3. Advanced web programming ═══════════════════════
        new(3, "برمجة الويب المتقدمة", "901201", 4, "🌐", "linear-gradient(135deg,#43e97b,#38f9d7)", Range(1, 10).Concat(Range(21, 25)).ToArray(),
            new FileSeed[]
            {
                new("بنية تطبيقات الويب.pdf", FileType.PDF, "العميل والخادم وبروتوكول HTTP", new DateTime(2026, 9, 4, 10, 0, 0), """
                    تعتمد تطبيقات الويب على نموذج العميل والخادم، حيث يرسل العميل وهو المتصفح عادة طلباً إلى الخادم عبر بروتوكول HTTP، فيعالج الخادم الطلب ويعيد استجابة تحتوي على صفحة HTML أو بيانات بصيغة JSON. ويتكون كل طلب من طريقة مثل GET أو POST، وعنوان URL، وترويسات، وجسم اختياري.

                    تُصنف رموز حالة HTTP إلى خمس فئات: رموز 1xx للمعلومات، و2xx للنجاح مثل 200 OK و201 Created، و3xx لإعادة التوجيه، و4xx لأخطاء العميل مثل 404 Not Found و401 Unauthorized، و5xx لأخطاء الخادم مثل 500 Internal Server Error. وفهم هذه الرموز ضروري لتشخيص المشكلات.

                    تطورت بنية تطبيقات الويب من الصفحات متعددة التحميل حيث يُعاد تحميل الصفحة كاملة مع كل تفاعل، إلى تطبيقات الصفحة الواحدة SPA التي تحمّل الصفحة مرة واحدة ثم تحدث أجزاءها ديناميكياً. وتوجد أيضاً أطر هجينة مثل Blazor و Next.js تجمع بين التصيير على الخادم والتفاعلية في المتصفح.

                    بروتوكول HTTP عديم الحالة، أي أن الخادم لا يتذكر الطلبات السابقة تلقائياً. لذلك تُستخدم ملفات تعريف الارتباط والجلسات والرموز المميزة مثل JWT لتتبع هوية المستخدم بين الطلبات.
                    """),
                new("JavaScript غير المتزامنة.pptx", FileType.PPT, "Callbacks و Promises و async/await", new DateTime(2026, 9, 11, 9, 30, 0), """
                    لماذا البرمجة غير المتزامنة؟
                    • JavaScript تعمل بخيط تنفيذ واحد
                    • العمليات البطيئة كطلبات الشبكة يجب ألا تجمّد الواجهة
                    • حلقة الأحداث Event Loop تنظم تنفيذ المهام

                    دوال الاستدعاء Callbacks
                    • تمرير دالة تُنفذ عند انتهاء العملية
                    • تداخلها يؤدي إلى ما يسمى جحيم الاستدعاءات
                    • صعوبة معالجة الأخطاء

                    الوعود Promises
                    • كائن يمثل نتيجة مستقبلية: معلق أو منجز أو مرفوض
                    • ربط العمليات بـ then ومعالجة الأخطاء بـ catch
                    • Promise.all لتنفيذ عدة عمليات بالتوازي

                    async و await
                    • كتابة كود غير متزامن بأسلوب يشبه المتزامن
                    • await توقف الدالة حتى يُحسم الوعد دون تجميد الواجهة
                    • معالجة الأخطاء باستخدام try و catch
                    """),
                new("تصميم واجهات REST.docx", FileType.Word, "مبادئ تصميم واجهات برمجة التطبيقات", new DateTime(2026, 9, 18, 11, 0, 0), """
                    REST هو أسلوب معماري لتصميم واجهات برمجة التطبيقات عبر الويب، يقوم على التعامل مع البيانات كموارد يُشار إليها بعناوين URL، ويُتعامل معها باستخدام طرق HTTP القياسية. فمثلاً يمثل العنوان /api/students مجموعة الطلاب، ويمثل /api/students/15 طالباً محدداً.

                    تُستخدم طرق HTTP وفق معانيها: GET لقراءة مورد دون تغييره، وPOST لإنشاء مورد جديد، وPUT لاستبدال مورد كامل، وPATCH لتعديل جزئي، وDELETE للحذف. وتُعد الطرق GET و PUT و DELETE متساوية الأثر Idempotent، أي أن تكرار الطلب نفسه لا يغير النتيجة بعد المرة الأولى.

                    من الممارسات الجيدة استخدام الأسماء بصيغة الجمع بدلاً من الأفعال في العناوين، وإعادة رموز الحالة المناسبة، ودعم التصفح الجزئي للنتائج الكبيرة Pagination، وإدارة الإصدارات مثل /api/v1 حتى لا تتأثر التطبيقات القديمة عند تطوير الواجهة.

                    يجب حماية واجهات REST بالمصادقة، وغالباً ما تُستخدم رموز JWT أو بروتوكول OAuth 2.0، مع التحقق من صحة جميع المدخلات وتحديد معدل الطلبات لمنع إساءة الاستخدام. كما يُنصح بتوثيق الواجهة باستخدام معيار OpenAPI وأداة Swagger.
                    """),
                new("أمن تطبيقات الويب.pdf", FileType.PDF, "أشهر الثغرات وطرق الوقاية منها", new DateTime(2026, 9, 25, 13, 15, 0), """
                    تنشر مؤسسة OWASP قائمة دورية بأخطر عشر ثغرات تصيب تطبيقات الويب، وتُعد مرجعاً أساسياً للمطورين. ومن أبرز هذه الثغرات حقن SQL، والبرمجة النصية عبر المواقع XSS، وضعف التحكم في الوصول، والإعدادات الأمنية الخاطئة، واستخدام مكونات ذات ثغرات معروفة.

                    يحدث حقن SQL عندما يُدمج إدخال المستخدم مباشرة في استعلام قاعدة البيانات، مما يسمح للمهاجم بتنفيذ أوامر غير مقصودة كقراءة جميع الحسابات أو حذف الجداول. والوقاية الأساسية هي استخدام الاستعلامات ذات المعاملات أو أدوات ربط الكائنات بالجداول مثل Entity Framework، وعدم بناء الاستعلامات بدمج النصوص.

                    أما ثغرة XSS فتحدث عندما يعرض التطبيق مدخلات المستخدم في الصفحة دون ترميز، فيتمكن المهاجم من حقن شيفرة JavaScript تعمل في متصفحات الضحايا وتسرق جلساتهم. والحل هو ترميز المخرجات تلقائياً، وهو ما تفعله أطر مثل Blazor و React افتراضياً، إضافة إلى سياسة أمن المحتوى CSP.

                    من الممارسات الضرورية أيضاً تخزين كلمات المرور مجزأة بخوارزميات بطيئة مثل bcrypt بدلاً من تخزينها كنص صريح، واستخدام HTTPS في كل الصفحات، والحماية من هجمات تزوير الطلبات CSRF عبر رموز مضادة للتزوير.
                    """),
            },
            new QuizSeed[]
            {
                new("اختبار HTTP والبرمجة غير المتزامنة", new[] { 4, 2, 0, 3, 1 }, new QuestionSeed[]
                {
                    new("ما رمز الحالة الذي يعني أن المورد غير موجود؟", new[] { "200", "301", "404", "500" }, 2),
                    new("أي طريقة HTTP تُستخدم لإنشاء مورد جديد؟", new[] { "GET", "POST", "DELETE", "HEAD" }, 1),
                    new("ماذا يعني أن بروتوكول HTTP عديم الحالة؟", new[] { "لا يدعم التشفير", "الخادم لا يتذكر الطلبات السابقة تلقائياً", "لا يرسل ترويسات", "لا يعمل مع JSON" }, 1),
                    new("ما الحالات الثلاث للوعد Promise؟", new[] { "بداية ووسط ونهاية", "معلق ومنجز ومرفوض", "صحيح وخطأ وفارغ", "متزامن وغير متزامن ومتوازي" }, 1),
                    new("ما وظيفة Promise.all؟", new[] { "إلغاء جميع الوعود", "تنفيذ عدة وعود بالتوازي وانتظارها جميعاً", "تحويل الوعد إلى Callback", "تنفيذ الوعود واحداً تلو الآخر ببطء" }, 1),
                }),
                new("اختبار REST وأمن الويب", new[] { 1, 3, 4, 2, 0 }, new QuestionSeed[]
                {
                    new("أي عنوان يتبع ممارسات REST الجيدة؟", new[] { "/api/getStudents", "/api/students", "/api/student_list_all", "/api/doGetStudent" }, 1),
                    new("أي طريقة HTTP ليست متساوية الأثر Idempotent؟", new[] { "GET", "PUT", "DELETE", "POST" }, 3),
                    new("ما الوقاية الأساسية من حقن SQL؟", new[] { "إخفاء رسائل الخطأ فقط", "الاستعلامات ذات المعاملات", "استخدام HTTP بدلاً من HTTPS", "تكبير حجم قاعدة البيانات" }, 1),
                    new("أي خوارزمية مناسبة لتخزين كلمات المرور؟", new[] { "MD5", "Base64", "bcrypt", "نص صريح" }, 2),
                    new("ما الجهة التي تنشر قائمة أخطر عشر ثغرات في تطبيقات الويب؟", new[] { "OWASP", "NIST", "IETF", "ICANN" }, 0),
                }),
            }),

        // ═══════════════════════ 4. Databases ═══════════════════════
        new(4, "قواعد البيانات", "901305", 4, "🗄️", "linear-gradient(135deg,#fa709a,#fee140)", Range(11, 25),
            new FileSeed[]
            {
                new("النموذج العلائقي.pdf", FileType.PDF, "الجداول والمفاتيح والعلاقات", new DateTime(2026, 9, 3, 12, 0, 0), """
                    النموذج العلائقي هو أكثر نماذج قواعد البيانات انتشاراً، وقد اقترحه إدجار كود عام 1970. ويُنظم البيانات في جداول تسمى علاقات، يتكون كل منها من صفوف تمثل السجلات وأعمدة تمثل الخصائص، ولكل عمود نطاق محدد من القيم المسموح بها.

                    المفتاح الأساسي هو عمود أو مجموعة أعمدة تميز كل صف في الجدول بشكل فريد، ولا يجوز أن تكون قيمته فارغة. أما المفتاح الأجنبي فهو عمود في جدول يشير إلى المفتاح الأساسي في جدول آخر، ويُستخدم لربط الجداول والحفاظ على التكامل المرجعي، بحيث لا يمكن الإشارة إلى سجل غير موجود.

                    تنقسم العلاقات بين الجداول إلى ثلاثة أنواع: علاقة واحد إلى واحد مثل الموظف وبطاقته الوظيفية، وعلاقة واحد إلى متعدد مثل القسم وموظفيه، وعلاقة متعدد إلى متعدد مثل الطلاب والمقررات، والتي تُنفذ باستخدام جدول وسيط يحتوي على مفتاحي الجدولين.

                    يُستخدم مخطط الكيانات والعلاقات ERD في مرحلة التصميم لتمثيل الكيانات وخصائصها والعلاقات بينها بشكل مرئي، ثم يُحوّل المخطط إلى جداول فعلية. ويساعد التصميم الجيد على تقليل التكرار وتسهيل الاستعلامات وضمان دقة البيانات.
                    """),
                new("لغة الاستعلام SQL.pptx", FileType.PPT, "أوامر SQL الأساسية بالأمثلة", new DateTime(2026, 9, 10, 10, 30, 0), """
                    أقسام لغة SQL
                    • لغة تعريف البيانات DDL: CREATE و ALTER و DROP
                    • لغة معالجة البيانات DML: SELECT و INSERT و UPDATE و DELETE
                    • لغة التحكم DCL: GRANT و REVOKE

                    الاستعلام بـ SELECT
                    • SELECT name FROM Students WHERE gpa > 3.5
                    • ORDER BY للترتيب و DISTINCT لإزالة التكرار
                    • LIKE للبحث بالأنماط

                    الدوال التجميعية
                    • COUNT و SUM و AVG و MIN و MAX
                    • GROUP BY لتجميع الصفوف
                    • HAVING لتصفية المجموعات بعد التجميع

                    الربط بين الجداول JOIN
                    • INNER JOIN: الصفوف المتطابقة في الجدولين فقط
                    • LEFT JOIN: كل صفوف الجدول الأيسر مع المطابق من الأيمن
                    • الربط يتم غالباً عبر المفتاح الأجنبي
                    """),
                new("التطبيع.docx", FileType.Word, "الصيغ الطبيعية الأولى والثانية والثالثة", new DateTime(2026, 9, 17, 9, 0, 0), """
                    التطبيع هو عملية تنظيم الجداول في قاعدة البيانات لتقليل تكرار البيانات وتجنب حالات الشذوذ عند الإدراج والتحديث والحذف. فعندما تتكرر معلومة في عدة صفوف، قد يُحدّث بعضها وينسى الآخر فتصبح البيانات متناقضة.

                    الصيغة الطبيعية الأولى 1NF تشترط أن تكون جميع القيم ذرية، أي أن كل خلية تحتوي على قيمة واحدة فقط، وألا توجد مجموعات متكررة من الأعمدة. فلا يجوز مثلاً تخزين عدة أرقام هواتف مفصولة بفواصل في خلية واحدة.

                    الصيغة الطبيعية الثانية 2NF تتطلب أن يكون الجدول في الصيغة الأولى، وأن تعتمد جميع الأعمدة غير المفتاحية على المفتاح الأساسي كاملاً لا على جزء منه، وهذا يهم الجداول ذات المفاتيح المركبة. أما الصيغة الطبيعية الثالثة 3NF فتشترط إضافة إلى ذلك عدم وجود اعتماد متعدٍ، أي ألا يعتمد عمود غير مفتاحي على عمود غير مفتاحي آخر.

                    رغم فوائد التطبيع، قد يلجأ المصممون أحياناً إلى عكس التطبيع بشكل مدروس في أنظمة التقارير والتحليل لتسريع الاستعلامات وتقليل عمليات الربط، مع تحمل كلفة إدارة التكرار.
                    """),
                new("المعاملات والتحكم بالتزامن.pdf", FileType.PDF, "خصائص ACID ومشكلات التزامن", new DateTime(2026, 9, 26, 14, 30, 0), """
                    المعاملة هي مجموعة من العمليات على قاعدة البيانات تُنفذ كوحدة واحدة، فإما أن تنجح جميعها أو تُلغى جميعها. والمثال الكلاسيكي هو تحويل مبلغ بين حسابين، إذ يجب الخصم من الحساب الأول والإضافة إلى الثاني معاً، ولا يُقبل تنفيذ إحدى العمليتين دون الأخرى.

                    تتصف المعاملات بخصائص ACID: الذرية Atomicity وتعني تنفيذ الكل أو لا شيء، والاتساق Consistency وتعني انتقال قاعدة البيانات من حالة صحيحة إلى أخرى صحيحة، والعزل Isolation وتعني عدم تأثر المعاملات المتزامنة ببعضها، والديمومة Durability وتعني بقاء نتائج المعاملة المؤكدة حتى عند انقطاع النظام.

                    عند تنفيذ معاملات متزامنة قد تظهر مشكلات مثل القراءة القذرة لبيانات لم تؤكد بعد، والقراءة غير القابلة للتكرار حين تتغير القيمة بين قراءتين داخل المعاملة نفسها، والقراءة الوهمية حين تظهر صفوف جديدة. وتعالج مستويات العزل المختلفة هذه المشكلات بدرجات متفاوتة.

                    تستخدم أنظمة إدارة قواعد البيانات آليات الأقفال أو التحكم المتفائل بالتزامن لضمان العزل. ويؤدي الاستخدام غير الحذر للأقفال إلى حالة الجمود Deadlock حين تنتظر معاملتان كل منهما الأخرى، فيكتشفها النظام ويلغي إحداهما.
                    """),
            },
            new QuizSeed[]
            {
                new("اختبار النموذج العلائقي و SQL", new[] { 3, 0, 4, 1, 2 }, new QuestionSeed[]
                {
                    new("ما الشرط الأساسي في المفتاح الأساسي؟", new[] { "أن يكون نصاً", "أن يكون فريداً وغير فارغ", "أن يتكرر", "أن يكون مفتاحاً أجنبياً" }, 1),
                    new("كيف تُنفذ علاقة متعدد إلى متعدد؟", new[] { "بعمود واحد", "بجدول وسيط", "بحذف أحد الجدولين", "لا يمكن تنفيذها" }, 1),
                    new("أي أمر ينتمي إلى لغة تعريف البيانات DDL؟", new[] { "SELECT", "INSERT", "CREATE", "UPDATE" }, 2),
                    new("ما الفرق بين WHERE و HAVING؟", new[] { "لا فرق بينهما", "HAVING تصفي المجموعات بعد GROUP BY", "WHERE تُستخدم بعد التجميع", "HAVING للترتيب" }, 1),
                    new("أي نوع ربط يعيد جميع صفوف الجدول الأيسر؟", new[] { "INNER JOIN", "LEFT JOIN", "CROSS JOIN فقط", "SELF JOIN" }, 1),
                }),
                new("اختبار التطبيع والمعاملات", new[] { 2, 1, 4, 0, 3 }, new QuestionSeed[]
                {
                    new("ما الهدف الرئيسي من التطبيع؟", new[] { "زيادة عدد الجداول فقط", "تقليل التكرار وتجنب الشذوذ", "تسريع الإنترنت", "تشفير البيانات" }, 1),
                    new("ماذا تشترط الصيغة الطبيعية الأولى؟", new[] { "عدم وجود اعتماد متعدٍ", "أن تكون جميع القيم ذرية", "وجود مفتاح مركب", "عكس التطبيع" }, 1),
                    new("ما الخاصية التي تعني «الكل أو لا شيء» في المعاملات؟", new[] { "الاتساق", "العزل", "الذرية", "الديمومة" }, 2),
                    new("ما اسم الحالة التي تنتظر فيها معاملتان كل منهما الأخرى؟", new[] { "القراءة القذرة", "الجمود Deadlock", "التطبيع", "الفهرسة" }, 1),
                    new("أي مشكلة تحدث عند قراءة بيانات لم تؤكد بعد؟", new[] { "القراءة القذرة", "القراءة الوهمية", "الجمود", "التكرار" }, 0),
                }),
            }),

        // ═══════════════════════ 5. Computer networks ═══════════════════════
        new(5, "شبكات الحاسوب", "901289", 5, "📡", "linear-gradient(135deg,#30cfd0,#330867)", Range(16, 30),
            new FileSeed[]
            {
                new("نموذج OSI.pdf", FileType.PDF, "الطبقات السبع ووظائفها", new DateTime(2026, 9, 2, 11, 0, 0), """
                    نموذج OSI هو نموذج مرجعي طورته المنظمة الدولية للمعايير ISO لتوصيف كيفية تواصل الأنظمة عبر الشبكة، ويقسم عملية الاتصال إلى سبع طبقات، لكل منها وظيفة محددة وتتعامل مع الطبقتين المجاورتين لها فقط. ويساعد هذا التقسيم على فهم الشبكات وتشخيص أعطالها وتطوير البروتوكولات بشكل مستقل.

                    تبدأ الطبقات من الأسفل بالطبقة المادية المسؤولة عن نقل البتات عبر الوسط كالأسلاك والإشارات اللاسلكية، ثم طبقة ربط البيانات التي تنظم الإطارات وتستخدم العناوين الفيزيائية MAC، ثم طبقة الشبكة المسؤولة عن العنونة المنطقية والتوجيه باستخدام عناوين IP.

                    تأتي بعد ذلك طبقة النقل التي تضمن توصيل البيانات بين التطبيقات من طرف إلى طرف عبر بروتوكولي TCP و UDP، ثم طبقة الجلسة التي تدير إنشاء الاتصالات وإنهاءها، وطبقة العرض المسؤولة عن تنسيق البيانات وتشفيرها وضغطها، وأخيراً طبقة التطبيقات التي يتعامل معها المستخدم عبر بروتوكولات مثل HTTP و DNS و SMTP.

                    عند إرسال البيانات تضيف كل طبقة ترويسة خاصة بها في عملية تسمى التغليف، وعند الاستقبال تُزال الترويسات بالترتيب العكسي. وتسمى وحدة البيانات في طبقة النقل مقطعاً، وفي طبقة الشبكة حزمة، وفي طبقة ربط البيانات إطاراً.
                    """),
                new("بروتوكولات TCP و UDP.pptx", FileType.PPT, "مقارنة بروتوكولي طبقة النقل", new DateTime(2026, 9, 9, 12, 0, 0), """
                    طبقة النقل
                    • توصيل البيانات بين التطبيقات عبر أرقام المنافذ Ports
                    • المنفذ 80 لـ HTTP و443 لـ HTTPS و53 لـ DNS
                    • بروتوكولان رئيسيان: TCP و UDP

                    بروتوكول TCP
                    • موجه بالاتصال: المصافحة الثلاثية SYN ثم SYN-ACK ثم ACK
                    • موثوق: إعادة إرسال المفقود وترتيب المقاطع
                    • التحكم في التدفق والازدحام

                    بروتوكول UDP
                    • عديم الاتصال وبدون ضمان للتوصيل
                    • ترويسة صغيرة وسرعة عالية
                    • مناسب للبث المباشر والألعاب ومكالمات الصوت و DNS

                    متى نستخدم كلاً منهما؟
                    • TCP عندما تكون الدقة أهم: الويب والبريد ونقل الملفات
                    • UDP عندما تكون السرعة أهم ويُحتمل فقدان بعض البيانات
                    """),
                new("عنونة IP والشبكات الفرعية.docx", FileType.Word, "عناوين IPv4 وتقسيم الشبكات", new DateTime(2026, 9, 16, 10, 0, 0), """
                    عنوان IPv4 هو رقم من 32 بتاً يُكتب على شكل أربعة أجزاء عشرية مفصولة بنقاط مثل 192.168.1.10، ويتكون من جزء يحدد الشبكة وجزء يحدد الجهاز داخلها. ويُحدد قناع الشبكة الفرعية الحد الفاصل بين الجزأين، فالقناع 255.255.255.0 أو /24 يعني أن أول 24 بتاً تمثل الشبكة.

                    يتيح تقسيم الشبكات الفرعية تجزئة شبكة كبيرة إلى شبكات أصغر لتحسين الأداء والأمان وتنظيم العناوين. فعند استعارة بتات من جزء الجهاز لصالح جزء الشبكة يزداد عدد الشبكات الفرعية ويقل عدد الأجهزة في كل منها. وعدد الأجهزة الصالحة في الشبكة يساوي 2 مرفوعة لعدد بتات الجهاز مطروحاً منها اثنان، لأن أول عنوان يمثل الشبكة وآخر عنوان للبث.

                    خُصصت نطاقات من العناوين للاستخدام الخاص داخل الشبكات المحلية، وهي 10.0.0.0/8 و172.16.0.0/12 و192.168.0.0/16، ولا تُوجّه هذه العناوين عبر الإنترنت مباشرة، بل تُترجم إلى عنوان عام باستخدام تقنية ترجمة عناوين الشبكة NAT.

                    بسبب نفاد عناوين IPv4 طُوّر الإصدار IPv6 الذي يستخدم 128 بتاً ويُكتب بالنظام الست عشري، مما يوفر عدداً هائلاً من العناوين، إضافة إلى تحسينات في الأمان والتهيئة التلقائية.
                    """),
                new("أجهزة الشبكات والتوجيه.pdf", FileType.PDF, "المحولات والموجهات وجداول التوجيه", new DateTime(2026, 9, 23, 13, 0, 0), """
                    تعمل المحولات Switches في طبقة ربط البيانات، وتربط الأجهزة داخل الشبكة المحلية نفسها. ويتعلم المحول عناوين MAC للأجهزة المتصلة بكل منفذ ويخزنها في جدول، ثم يرسل كل إطار إلى المنفذ المقصود فقط بدلاً من بثه لجميع المنافذ كما كانت تفعل الموزعات القديمة Hubs.

                    تعمل الموجهات Routers في طبقة الشبكة، وتربط بين شبكات مختلفة، وتحدد أفضل مسار لكل حزمة بناءً على عنوان IP الوجهة وجدول التوجيه. ويحتوي جدول التوجيه على الشبكات المعروفة والواجهة أو الموجه التالي المؤدي إلى كل منها، إضافة إلى مسار افتراضي للوجهات غير المعروفة.

                    يمكن بناء جداول التوجيه يدوياً بالتوجيه الثابت المناسب للشبكات الصغيرة، أو آلياً بالتوجيه الديناميكي باستخدام بروتوكولات مثل RIP الذي يعتمد على عدد القفزات، و OSPF الذي يحسب أقصر مسار وفق كلفة الروابط ويتكيف بسرعة مع تغير الشبكة.

                    تُستخدم الشبكات المحلية الافتراضية VLAN لتقسيم المحول الواحد منطقياً إلى عدة شبكات معزولة، مما يحسن الأمان ويقلل نطاق البث. كما تُستخدم الجدران النارية لتصفية الحركة بين الشبكات وفق قواعد محددة.
                    """),
            },
            new QuizSeed[]
            {
                new("اختبار نموذج OSI وطبقة النقل", new[] { 1, 3, 0, 4, 2 }, new QuestionSeed[]
                {
                    new("كم عدد طبقات نموذج OSI؟", new[] { "4", "5", "7", "9" }, 2),
                    new("في أي طبقة تعمل عناوين IP؟", new[] { "طبقة ربط البيانات", "طبقة الشبكة", "طبقة النقل", "الطبقة المادية" }, 1),
                    new("ما اسم وحدة البيانات في طبقة ربط البيانات؟", new[] { "مقطع", "حزمة", "إطار", "رسالة" }, 2),
                    new("أي بروتوكول يستخدم المصافحة الثلاثية؟", new[] { "UDP", "TCP", "ICMP", "ARP" }, 1),
                    new("أي بروتوكول أنسب للبث المباشر للفيديو؟", new[] { "TCP", "UDP", "FTP", "SMTP" }, 1),
                }),
                new("اختبار العنونة والتوجيه", new[] { 0, 2, 4, 1, 3 }, new QuestionSeed[]
                {
                    new("كم عدد الأجهزة الصالحة في شبكة /24؟", new[] { "256", "254", "255", "128" }, 1),
                    new("أي نطاق من العناوين مخصص للاستخدام الخاص؟", new[] { "8.8.8.0/24", "192.168.0.0/16", "200.1.1.0/24", "1.1.1.0/24" }, 1),
                    new("في أي طبقة يعمل المحول Switch؟", new[] { "طبقة ربط البيانات", "طبقة التطبيقات", "طبقة النقل", "طبقة العرض" }, 0),
                    new("أي بروتوكول توجيه يحسب أقصر مسار وفق كلفة الروابط؟", new[] { "RIP", "OSPF", "HTTP", "DHCP" }, 1),
                    new("كم بتاً يستخدم عنوان IPv6؟", new[] { "32", "64", "128", "256" }, 2),
                }),
            }),

        // ═══════════════════════ 6. Software engineering ═══════════════════════
        new(6, "هندسة البرمجيات", "901401", 6, "🛠️", "linear-gradient(135deg,#f093fb,#f5576c)", Range(1, 8).Concat(Range(21, 30)).ToArray(),
            new FileSeed[]
            {
                new("دورة حياة تطوير البرمجيات.pdf", FileType.PDF, "مراحل SDLC ونماذجها", new DateTime(2026, 9, 1, 13, 0, 0), """
                    دورة حياة تطوير البرمجيات SDLC هي إطار منظم يصف المراحل التي يمر بها المنتج البرمجي من الفكرة حتى التشغيل والصيانة. وتشمل المراحل الأساسية: التخطيط، وتحليل المتطلبات، والتصميم، والتنفيذ أو البرمجة، والاختبار، والنشر، والصيانة. ويهدف هذا الإطار إلى إنتاج برمجيات عالية الجودة ضمن الوقت والميزانية المحددين.

                    يُعد نموذج الشلال من أقدم النماذج، وفيه تُنفذ المراحل بشكل متسلسل، ولا تبدأ مرحلة قبل انتهاء سابقتها. ويناسب هذا النموذج المشاريع ذات المتطلبات الواضحة والثابتة، لكن عيبه الرئيسي صعوبة التعامل مع تغير المتطلبات، واكتشاف الأخطاء في وقت متأخر حين تكون كلفة إصلاحها مرتفعة.

                    ظهرت نماذج تكرارية وتزايدية لمعالجة هذه المشكلة، مثل النموذج الحلزوني الذي يركز على تحليل المخاطر في كل دورة، ونموذج V الذي يربط كل مرحلة تطوير بمرحلة اختبار مقابلة لها. ثم انتشرت المنهجيات الرشيقة التي تقسم العمل إلى دورات قصيرة تنتج في نهاية كل منها جزءاً عاملاً من البرنامج.

                    يعتمد اختيار النموذج المناسب على حجم المشروع ودرجة وضوح المتطلبات ومستوى المخاطر ومدى مشاركة العميل. ومن المهم أن يدرك الفريق أن الصيانة غالباً ما تستهلك الجزء الأكبر من كلفة البرمجيات على مدى عمرها.
                    """),
                new("منهجية Scrum.pptx", FileType.PPT, "الأدوار والأحداث والمخرجات في Scrum", new DateTime(2026, 9, 8, 9, 0, 0), """
                    ما هو Scrum؟
                    • إطار عمل رشيق لإدارة المشاريع المعقدة
                    • العمل في دورات قصيرة ثابتة تسمى Sprint من أسبوع إلى أربعة أسابيع
                    • تسليم زيادة عاملة من المنتج في نهاية كل دورة

                    الأدوار الثلاثة
                    • مالك المنتج: يحدد الأولويات ويدير قائمة المنتج
                    • قائد Scrum: يزيل العوائق ويضمن تطبيق الإطار
                    • فريق التطوير: ينفذ العمل وينظم نفسه ذاتياً

                    الأحداث
                    • تخطيط الدورة: اختيار العناصر التي ستُنجز
                    • الاجتماع اليومي: 15 دقيقة لمتابعة التقدم والعوائق
                    • مراجعة الدورة وعرض ما أُنجز ثم الاستعادة لتحسين العملية

                    المخرجات
                    • قائمة المنتج Product Backlog
                    • قائمة الدورة Sprint Backlog
                    • الزيادة Increment وتعريف الإنجاز Definition of Done
                    """),
                new("هندسة المتطلبات.docx", FileType.Word, "جمع المتطلبات وتوثيقها", new DateTime(2026, 9, 15, 11, 30, 0), """
                    هندسة المتطلبات هي عملية اكتشاف احتياجات أصحاب المصلحة وتحليلها وتوثيقها والتحقق منها وإدارتها طوال المشروع. وتُعد من أهم مراحل التطوير، إذ تشير الدراسات إلى أن نسبة كبيرة من فشل المشاريع البرمجية يعود إلى متطلبات غير واضحة أو ناقصة أو متغيرة دون إدارة.

                    تنقسم المتطلبات إلى متطلبات وظيفية تصف ما يجب أن يفعله النظام، مثل «يجب أن يتمكن الطالب من تسليم الاختبار إلكترونياً»، ومتطلبات غير وظيفية تصف خصائص جودة النظام مثل الأداء والأمان وسهولة الاستخدام وقابلية التوسع، كأن «يستجيب النظام خلال ثانيتين لـ 95% من الطلبات».

                    من أساليب جمع المتطلبات المقابلات مع المستخدمين، والاستبيانات، وورش العمل، ومراقبة المستخدمين أثناء عملهم، ودراسة الأنظمة الحالية، وبناء النماذج الأولية التي تساعد العميل على تصور النظام وتوضيح ما يريده فعلاً.

                    تُوثق المتطلبات في وثيقة مواصفات متطلبات البرمجيات SRS، أو في المنهجيات الرشيقة على شكل قصص مستخدم بصيغة «بصفتي ... أريد ... حتى ...» مع معايير قبول واضحة. ويجب أن تكون المتطلبات الجيدة واضحة وقابلة للاختبار ومتسقة وقابلة للتتبع.
                    """),
                new("اختبار البرمجيات.pdf", FileType.PDF, "مستويات الاختبار وأنواعه", new DateTime(2026, 9, 22, 10, 0, 0), """
                    اختبار البرمجيات هو عملية تقييم النظام للتحقق من أنه يلبي المتطلبات ولاكتشاف الأخطاء قبل وصولها إلى المستخدمين. وكلما اكتُشف الخطأ مبكراً انخفضت كلفة إصلاحه بشكل كبير، لذلك يُدمج الاختبار في جميع مراحل التطوير لا في نهايتها فقط.

                    تتدرج مستويات الاختبار من اختبار الوحدة الذي يختبر أصغر جزء قابل للاختبار كدالة أو صنف بشكل معزول، إلى اختبار التكامل الذي يتحقق من تفاعل الوحدات معاً، ثم اختبار النظام الذي يختبر النظام كاملاً، وأخيراً اختبار القبول الذي يجريه العميل أو المستخدمون للتأكد من أن النظام يلبي احتياجاتهم.

                    يُفرق بين اختبار الصندوق الأسود الذي يركز على المدخلات والمخرجات دون النظر إلى الكود الداخلي، واختبار الصندوق الأبيض الذي يعتمد على معرفة البنية الداخلية ويهدف إلى تغطية المسارات والفروع. ومن تقنيات الصندوق الأسود تقسيم المدخلات إلى فئات متكافئة وتحليل القيم الحدية.

                    في التطوير الحديث تُؤتمت الاختبارات وتُشغل تلقائياً مع كل تعديل ضمن خطوط التكامل المستمر CI، ويتبع بعض الفرق أسلوب التطوير الموجه بالاختبار TDD الذي يُكتب فيه الاختبار قبل الكود. كما يُستخدم اختبار الانحدار للتأكد من أن التعديلات الجديدة لم تكسر وظائف سابقة.
                    """),
            },
            new QuizSeed[]
            {
                new("اختبار دورة الحياة و Scrum", new[] { 4, 1, 3, 2, 0 }, new QuestionSeed[]
                {
                    new("ما العيب الرئيسي لنموذج الشلال؟", new[] { "كثرة الاجتماعات", "صعوبة التعامل مع تغير المتطلبات", "عدم وجود مرحلة تصميم", "سرعته الزائدة" }, 1),
                    new("أي نموذج يركز على تحليل المخاطر في كل دورة؟", new[] { "الشلال", "الحلزوني", "Scrum", "Kanban" }, 1),
                    new("من المسؤول عن ترتيب أولويات قائمة المنتج في Scrum؟", new[] { "قائد Scrum", "مالك المنتج", "فريق التطوير", "العميل النهائي فقط" }, 1),
                    new("كم مدة الاجتماع اليومي في Scrum؟", new[] { "15 دقيقة", "ساعة", "ساعتان", "يوم كامل" }, 0),
                    new("أي مرحلة تستهلك غالباً الجزء الأكبر من كلفة البرمجيات على مدى عمرها؟", new[] { "التخطيط", "التصميم", "الصيانة", "الاختبار" }, 2),
                }),
                new("اختبار المتطلبات والاختبار", new[] { 3, 0, 2, 4, 1 }, new QuestionSeed[]
                {
                    new("أي مما يلي يُعد متطلباً غير وظيفي؟", new[] { "تسجيل الدخول", "إضافة مادة", "الاستجابة خلال ثانيتين", "طباعة التقرير" }, 2),
                    new("ما صيغة قصة المستخدم؟", new[] { "إذا ... فإن ...", "بصفتي ... أريد ... حتى ...", "ابدأ ... انتهِ", "مدخلات ... مخرجات" }, 1),
                    new("أي مستوى اختبار يختبر دالة أو صنفاً بشكل معزول؟", new[] { "اختبار القبول", "اختبار النظام", "اختبار الوحدة", "اختبار التكامل" }, 2),
                    new("ما الذي يميز اختبار الصندوق الأبيض؟", new[] { "لا يحتاج إلى معرفة الكود", "يعتمد على معرفة البنية الداخلية للكود", "يجريه العميل فقط", "يختبر الواجهة فقط" }, 1),
                    new("في أسلوب TDD متى يُكتب الاختبار؟", new[] { "بعد النشر", "قبل كتابة الكود", "بعد انتهاء المشروع", "لا تُكتب اختبارات" }, 1),
                }),
            }),
    };
}
