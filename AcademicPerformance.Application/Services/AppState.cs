using AcademicPerformance.Domain.Entities;
using System.IO.Compression;
using AcademicPerformance.Domain.Enums;
using AcademicPerformance.Domain.Interfaces;
using AcademicPerformance.Application.DTOs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AcademicPerformance.Application.Services;

/// <summary>Per-course counts used by dashboards, computed with a fixed number of queries.</summary>
public record CourseSummary(int Files, int Quizzes, double AverageScore);

public class AppState
{
    private readonly IUserRepository _users;
    private readonly ICourseRepository _courses;
    private readonly IFileRepository _files;
    private readonly IEnrollmentRepository _enrollments;
    private readonly IQuizRepository _quizzes;
    private readonly IAttemptRepository _attempts;
    private readonly IAnnouncementRepository _announcements;
    private readonly IPasswordHasher _hasher;
    private readonly ISectionRepository _sections;
    private readonly IDocumentTextExtractor _extractor;
    private readonly LoginThrottle _throttle;
    private readonly ILogger<AppState> _log;

    // Registered as Scoped: one instance per Blazor circuit (i.e. per browser tab / user session).
    // Nothing is loaded here; shared lists are read lazily on first use (see the caches below).
    public AppState(
        IUserRepository users,
        ICourseRepository courses,
        IFileRepository files,
        IEnrollmentRepository enrollments,
        IQuizRepository quizzes,
        IAttemptRepository attempts,
        IAnnouncementRepository announcements,
        IPasswordHasher hasher,
        ISectionRepository sections,
        IDocumentTextExtractor extractor,
        LoginThrottle throttle,
        ILogger<AppState>? log = null)
    {
        _users = users;
        _courses = courses;
        _files = files;
        _enrollments = enrollments;
        _quizzes = quizzes;
        _attempts = attempts;
        _announcements = announcements;
        _hasher = hasher;
        _sections = sections;
        _extractor = extractor;
        _throttle = throttle;
        _log = log ?? NullLogger<AppState>.Instance;
    }

    public AppUser? CurrentUser { get; private set; }

    /// <summary>A stored session older than this counts as logged out when it is restored.</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);

    /// <summary>When the password login that started this session happened (UTC); kept across refreshes.</summary>
    public DateTime? SessionIssuedAtUtc { get; private set; }
    public event Action? OnChange;
    public event Action<AppNotification>? OnNotify;
    public event Action? OnThemeChange;

    public bool IsDarkMode { get; private set; } = false;
    public AppLanguage Language { get; private set; } = AppLanguage.Arabic;
    public bool IsArabic => Language == AppLanguage.Arabic;

    // ── Lazy caches of small shared tables. Read on first access, dropped by InvalidateCache() after any change. ──
    private List<AppUser>? _usersCache;
    private List<CourseModel>? _coursesCache;
    private List<StudentCourse>? _enrollmentsCache;
    private List<Quiz>? _quizzesCache;

    public List<AppUser> Users => _usersCache ??= _users.GetAll();
    public List<CourseModel> Courses => _coursesCache ??= _courses.GetAll();
    public List<StudentCourse> Enrollments => _enrollmentsCache ??= _enrollments.GetAll();
    public List<Quiz> Quizzes => _quizzesCache ??= _quizzes.GetAll();

    /// <summary>Forgets the cached lists; the next access re-reads them (other users may have changed them).</summary>
    public void InvalidateCache()
    {
        _usersCache = null;
        _coursesCache = null;
        _enrollmentsCache = null;
        _quizzesCache = null;
    }

    [Obsolete("Use InvalidateCache(); kept for older callers.")]
    public void ReloadCaches() => InvalidateCache();

    public void ToggleDarkMode() => SetDarkMode(!IsDarkMode);

    public void SetDarkMode(bool dark)
    {
        if (IsDarkMode == dark) return;
        IsDarkMode = dark;
        OnThemeChange?.Invoke();
        Notify_State();
    }
    /// <summary>Sets the language for <see cref="T"/>; the Web layer passes the request culture when the circuit starts.</summary>
    public void SetLanguage(AppLanguage language) => Language = language;
    public void ToggleLanguage() { Language = IsArabic ? AppLanguage.English : AppLanguage.Arabic; OnThemeChange?.Invoke(); Notify_State(); }
    public string T(string ar, string en) => IsArabic ? ar : en;

    public void Notify(string msg, string type = "success")
    {
        string icon = type switch { "success" => "✅", "error" => "❌", "warning" => "⚠️", _ => "ℹ️" };
        OnNotify?.Invoke(new AppNotification { Message = msg, Type = type, Icon = icon });
    }

    // ── Validation & save helpers ──
    public const int MaxNameLength = 200;
    public const int MaxUsernameLength = 100;
    /// <summary>Applies to new passwords only; the seeded demo accounts keep their short password.</summary>
    public const int MinPasswordLength = 8;
    public const int MaxAnnouncementLength = 4000;

    private bool Fail(string message) { Notify(message, "error"); return false; }

    private bool IsAdmin => CurrentUser?.Role == UserRole.Admin;

    /// <summary>Runs a write; on a database error logs it, shows an Arabic toast and returns false.</summary>
    private bool TrySave(Action save, string failureMessage)
    {
        try
        {
            save();
            InvalidateCache();
            return true;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Save failed: {Message}", failureMessage);
            Notify(failureMessage, "error");
            return false;
        }
    }

    // ── Session ──
    public bool Login(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)) return false;
        if (username.Length > MaxUsernameLength) return false;
        if (_throttle.LockoutRemaining(username) != null) return false;

        var user = _users.GetByUsername(username.Trim());
        // Unknown usernames still pay for a BCrypt verify, so response time doesn't reveal which accounts exist.
        var passwordOk = _hasher.Verify(password, user?.Password ?? _hasher.DummyHash);
        if (user == null || !passwordOk)
        {
            _throttle.RegisterFailure(username);
            return false;
        }
        _throttle.Reset(username);

        InvalidateCache();
        CurrentUser = user;
        SessionIssuedAtUtc = DateTime.UtcNow;
        Notify($"أهلاً {user.Name}! 👋");
        Notify_State();
        return true;
    }

    /// <summary>Time left before this username may try to log in again, or null when it is not locked.</summary>
    public TimeSpan? LoginLockoutRemaining(string username) =>
        string.IsNullOrWhiteSpace(username) ? null : _throttle.LockoutRemaining(username);

    public void Logout() { CurrentUser = null; SessionIssuedAtUtc = null; InvalidateCache(); Notify_State(); }

    /// <summary>
    /// Restores a session (e.g. after a page refresh) without a password or welcome toast.
    /// Returns false, leaving the user logged out, when the session is older than <see cref="SessionLifetime"/>.
    /// </summary>
    public bool RestoreUser(int userId, DateTime issuedAtUtc)
    {
        if (userId <= 0) return false;
        var age = DateTime.UtcNow - issuedAtUtc;
        if (age < TimeSpan.Zero || age > SessionLifetime) return false;
        var user = _users.GetById(userId);
        if (user == null) return false;
        InvalidateCache();
        CurrentUser = user;
        SessionIssuedAtUtc = issuedAtUtc;
        Notify_State();
        return true;
    }

    // ── Courses ──
    public List<CourseModel> GetCoursesForCurrentUser()
    {
        if (CurrentUser == null) return new();
        var user = CurrentUser;
        return user.Role switch
        {
            UserRole.Student => Courses.Where(c => Enrollments.Any(e => e.StudentId == user.Id && e.CourseId == c.Id)).ToList(),
            UserRole.Teacher => Courses.Where(c => c.TeacherId == user.Id).ToList(),
            UserRole.Admin => Courses.ToList(),
            _ => new()
        };
    }

    public CourseModel? GetCourse(int id) => Courses.FirstOrDefault(c => c.Id == id);
    public string GetTeacherName(int teachId) => Users.FirstOrDefault(u => u.Id == teachId)?.Name ?? "—";

    public bool AddCourse(CourseModel c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (!IsAdmin) return Fail("إضافة المواد للمدير فقط");
        c.Title = c.Title?.Trim() ?? "";
        c.Code = c.Code?.Trim() ?? "";
        if (c.Title.Length == 0 || c.Title.Length > MaxNameLength) return Fail("اسم المادة مطلوب ولا يتجاوز 200 حرف");
        if (c.Code.Length == 0 || c.Code.Length > 20) return Fail("رمز المادة مطلوب ولا يتجاوز 20 حرفاً");
        if (!Users.Any(u => u.Id == c.TeacherId && u.Role == UserRole.Teacher)) return Fail("اختر معلماً صحيحاً للمادة");
        if (Courses.Any(x => x.Code.Equals(c.Code, StringComparison.OrdinalIgnoreCase))) return Fail("رمز المادة مستخدم مسبقاً");

        c.CreatedAt = DateTime.Now;
        if (!TrySave(() => _courses.Add(c), "تعذّر حفظ المادة")) return false;
        Notify($"تمت إضافة المادة: {c.Title}");
        Notify_State();
        return true;
    }

    /// <summary>File, quiz and average-score counts for every course in three queries (no per-course loop).</summary>
    public Dictionary<int, CourseSummary> GetCourseSummaries()
    {
        var fileCounts = _files.CountByCourse();
        var quizCounts = Quizzes.GroupBy(q => q.CourseId).ToDictionary(g => g.Key, g => g.Count());
        var averages = _attempts.AverageScoreByCourse();
        return Courses.ToDictionary(c => c.Id, c => new CourseSummary(
            fileCounts.GetValueOrDefault(c.Id), quizCounts.GetValueOrDefault(c.Id), averages.GetValueOrDefault(c.Id)));
    }

    public double CourseAverageScore(int courseId) => _attempts.AverageScoreByCourse().GetValueOrDefault(courseId);

    // ── Files ──
    public List<CourseFile> GetFilesForCourse(int courseId) => courseId <= 0 ? new() : _files.GetForCourse(courseId);

    public const long MaxUploadBytes = 10 * 1024 * 1024;
    public static readonly IReadOnlyDictionary<string, string> AllowedUploadTypes = new Dictionary<string, string>
    {
        [".pdf"] = "application/pdf",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
    };

    /// <summary>Checks name, type and size before the file is read. Returns a localized error, or null when it may be uploaded.</summary>
    public string? ValidateUpload(string fileName, long size)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return T("اسم الملف مفقود.", "File name is missing.");
        if (fileName.Length > MaxNameLength) return T("اسم الملف طويل جداً.", "File name is too long.");
        if (!AllowedUploadTypes.ContainsKey(Path.GetExtension(fileName).ToLowerInvariant()))
            return T($"«{fileName}»: نوع غير مسموح. الأنواع المسموحة: PDF و PPTX و DOCX.",
                     $"\"{fileName}\": file type not allowed. Allowed types: PDF, PPTX, DOCX.");
        if (size <= 0) return T($"«{fileName}»: الملف فارغ.", $"\"{fileName}\": the file is empty.");
        var maxMb = MaxUploadBytes / (1024 * 1024);
        if (size > MaxUploadBytes) return T($"«{fileName}»: الحجم يتجاوز {maxMb} ميجابايت.", $"\"{fileName}\": larger than {maxMb} MB.");
        return null;
    }

    /// <summary>Full check of the uploaded bytes: the rules above plus a content check, so a renamed file is rejected.</summary>
    public string? ValidateUpload(string fileName, byte[] data)
    {
        var error = ValidateUpload(fileName, data.LongLength);
        if (error != null) return error;
        var kind = Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
        return CheckContent(fileName, data) switch
        {
            ContentCheck.Ok => null,
            ContentCheck.UnsafeArchive => T($"«{fileName}»: الملف يتضخم بشكل غير آمن عند فك ضغطه، ولا يمكن قبوله.",
                                            $"\"{fileName}\": the file expands to an unsafe size when unpacked and can't be accepted."),
            _ => T($"«{fileName}»: محتوى الملف لا يطابق امتداده — ليس ملف {kind} صالحاً.",
                   $"\"{fileName}\": the content does not match the extension — not a valid {kind} file.")
        };
    }

    private enum ContentCheck { Ok, Mismatch, UnsafeArchive }

    // ZIP-bomb limits, checked from the archive's directory headers before any entry is decompressed.
    private const long MaxUnpackedBytes = 100L * 1024 * 1024;
    private const int MaxCompressionRatio = 100;
    private const int MaxZipEntries = 10_000;

    /// <summary>
    /// The extension is only a claim: a PDF must start with "%PDF-", and a DOCX/PPTX must be a ZIP holding
    /// [Content_Types].xml plus its word/ or ppt/ folder, within the ZIP-bomb limits above.
    /// </summary>
    private static ContentCheck CheckContent(string fileName, byte[] data)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext == ".pdf") return data.AsSpan().StartsWith("%PDF-"u8) ? ContentCheck.Ok : ContentCheck.Mismatch;

        var folder = ext switch { ".docx" => "word/", ".pptx" => "ppt/", _ => null };
        if (folder == null) return ContentCheck.Mismatch;
        try
        {
            // Opening the archive and reading Entries only parses the central directory; nothing is inflated here.
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            var entries = zip.Entries;
            if (entries.Count > MaxZipEntries) return ContentCheck.UnsafeArchive;
            long total = 0;
            foreach (var e in entries)
            {
                total += e.Length;
                if (total > MaxUnpackedBytes) return ContentCheck.UnsafeArchive;
                if (e.Length > 0 && e.Length > MaxCompressionRatio * Math.Max(1, e.CompressedLength)) return ContentCheck.UnsafeArchive;
            }
            return zip.GetEntry("[Content_Types].xml") != null && entries.Any(e => e.FullName.StartsWith(folder, StringComparison.Ordinal))
                ? ContentCheck.Ok : ContentCheck.Mismatch;
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or IOException)
        {
            return ContentCheck.Mismatch; // not a readable ZIP
        }
    }

    /// <summary>Stores an uploaded file and its extracted text (for the viewer and the AI assistant).</summary>
    public bool AddFile(int courseId, string name, string desc, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var error = ValidateUpload(name, data);
        if (error != null) return Fail(error);
        if (!CanManageCourse(courseId)) return Fail("لا تملك صلاحية الرفع في هذه المادة");
        if ((desc ?? "").Length > 1000) return Fail("الوصف لا يتجاوز 1000 حرف");

        // A file can pass the content check and still be damaged inside; reject it instead of crashing the circuit.
        string content;
        try { content = _extractor.Extract(name, data); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Text extraction failed for upload {FileName}", name);
            return Fail(T($"«{name}»: تعذّرت قراءة محتوى الملف، قد يكون تالفاً.", $"\"{name}\": could not read the file's content; it may be corrupt."));
        }

        var ext = Path.GetExtension(name).ToLowerInvariant();
        var f = new CourseFile
        {
            CourseId = courseId,
            Name = name.Trim(),
            Description = (desc ?? "").Trim(),
            Type = DetectFileType(name),
            Content = content,
            FileData = data,
            ContentType = AllowedUploadTypes[ext],
            FileSize = data.LongLength,
            UploadedBy = CurrentUser!.Id,   // CanManageCourse above guarantees a logged-in user
            UploadedAt = DateTime.Now
        };
        if (!TrySave(() => _files.Add(f), $"تعذّر حفظ الملف «{name}»")) return false;
        Notify($"تم رفع: {name}");
        Notify_State();
        return true;
    }

    public bool DeleteFile(int courseId, int fileId)
    {
        if (!CanManageCourse(courseId)) return Fail("لا تملك صلاحية الحذف في هذه المادة");
        if (!_files.GetForCourse(courseId).Any(f => f.Id == fileId)) return Fail("الملف غير موجود في هذه المادة");
        if (!TrySave(() => _files.Delete(fileId), "تعذّر حذف الملف")) return false;
        Notify("تم حذف الملف", "warning");
        Notify_State();
        return true;
    }

    // ── Quizzes ──
    public List<Quiz> GetQuizzesForCourse(int courseId) => courseId <= 0 ? new() : _quizzes.GetForCourse(courseId);
    public Quiz? GetQuiz(int quizId) => quizId <= 0 ? null : _quizzes.GetById(quizId);

    /// <summary>Returns an Arabic error message, or null when the quiz is valid.</summary>
    public static string? ValidateQuiz(Quiz q)
    {
        if (string.IsNullOrWhiteSpace(q.Title)) return "أدخل عنوان الاختبار";
        if (q.Title.Length > MaxNameLength) return "عنوان الاختبار لا يتجاوز 200 حرف";
        if (q.EndDate <= q.StartDate) return "يجب أن يكون وقت الانتهاء بعد وقت البدء";
        if (q.DurationMinutes is < 1 or > 600) return "المدة بين دقيقة و600 دقيقة";
        if (q.Questions.Count is < 1 or > 100) return "عدد الأسئلة بين 1 و100";
        for (int i = 0; i < q.Questions.Count; i++)
        {
            var x = q.Questions[i];
            if (string.IsNullOrWhiteSpace(x.Text)) return $"السؤال {i + 1}: أدخل نص السؤال";
            if (x.Options.Count < 2 || x.Options.Any(string.IsNullOrWhiteSpace)) return $"السؤال {i + 1}: خياران على الأقل";
            if (x.Options.Distinct().Count() != x.Options.Count) return $"السؤال {i + 1}: الخيارات مكررة";
            if (!x.Options.Contains(x.CorrectAnswer)) return $"السؤال {i + 1}: الإجابة الصحيحة ليست من الخيارات";
        }
        return null;
    }

    public bool AddQuiz(Quiz q)
    {
        ArgumentNullException.ThrowIfNull(q);
        if (!CanManageCourse(q.CourseId)) return Fail("لا تملك صلاحية إنشاء اختبار في هذه المادة");
        var error = ValidateQuiz(q);
        if (error != null) return Fail(error);
        q.CreatedById = CurrentUser!.Id;   // the author is whoever is logged in, not what the form says
        q.CreatedAt = DateTime.Now;
        if (!TrySave(() => _quizzes.Add(q), "تعذّر حفظ الاختبار")) return false;
        Notify($"تم إنشاء الاختبار: {q.Title}");
        Notify_State();
        return true;
    }

    public bool DeleteQuiz(int quizId)
    {
        var q = GetQuiz(quizId);
        if (q == null) return Fail("الاختبار غير موجود");
        if (!CanManageCourse(q.CourseId)) return Fail("لا تملك صلاحية حذف هذا الاختبار");
        if (!TrySave(() => _quizzes.Delete(quizId), "تعذّر حذف الاختبار")) return false;
        Notify("تم حذف الاختبار", "warning");
        Notify_State();
        return true;
    }

    public void PublishResults(int quizId) => SetResultsPublished(quizId, true);
    public void UnpublishResults(int quizId) => SetResultsPublished(quizId, false);

    private void SetResultsPublished(int quizId, bool published)
    {
        var q = GetQuiz(quizId);
        if (q == null || !CanManageCourse(q.CourseId)) { Fail("لا تملك صلاحية تعديل هذا الاختبار"); return; }
        q.ResultsPublished = published;
        if (!TrySave(() => _quizzes.Update(q), "تعذّر تحديث الاختبار")) return;
        Notify(published ? $"تم نشر نتائج: {q.Title} ✅" : $"تم إخفاء نتائج: {q.Title}", published ? "success" : "warning");
        Notify_State();
    }

    // ── Attempts ──
    public List<QuizAttempt> GetAttemptsForQuiz(int quizId) => _attempts.GetForQuiz(quizId);
    public List<QuizAttempt> GetAttemptsForStudent(int sid) => _attempts.GetForStudent(sid);
    public bool HasAttempted(int quizId, int sid) => quizId > 0 && sid > 0 && _attempts.HasAttempted(quizId, sid);
    public QuizAttempt? GetAttempt(int quizId, int sid) => _attempts.Get(quizId, sid);

    /// <summary>All attempts on a course's quizzes in two queries.</summary>
    public List<QuizAttempt> GetAttemptsForCourse(int courseId) =>
        _attempts.GetForQuizzes(GetQuizzesForCourse(courseId).Select(q => q.Id));

    /// <summary>Submission grace period after the window closes (auto-submit at the deadline can arrive a little late).</summary>
    public static readonly TimeSpan SubmitGrace = TimeSpan.FromMinutes(2);

    /// <summary>Extra time after an attempt's own duration (start + DurationMinutes) for a late auto-submit to arrive.</summary>
    public static readonly TimeSpan AttemptGrace = TimeSpan.FromSeconds(30);

    /// <summary>Last moment an attempt's answers are accepted: its own duration or the quiz window, whichever ends first, plus grace.</summary>
    public static DateTime AttemptDeadline(Quiz quiz, DateTime startedAt) =>
        new[] { startedAt.AddMinutes(quiz.DurationMinutes) + AttemptGrace, quiz.EndDate + SubmitGrace }.Min();

    /// <summary>
    /// Validates and stores the current student's attempt. The score is recomputed on the server.
    /// A submission after the deadline is not refused when the server holds a draft: the attempt is finalized with
    /// the draft's answers, which can only have been saved before the deadline (see <see cref="SaveDraft"/>).
    /// </summary>
    public bool SubmitAttempt(QuizAttempt a)
    {
        ArgumentNullException.ThrowIfNull(a);
        if (CurrentUser?.Role != UserRole.Student || CurrentUser.Id != a.StudentId) return Fail(T("لا يمكن تسليم هذا الاختبار", "This quiz can't be submitted"));
        var quiz = GetQuiz(a.QuizId);
        if (quiz == null) return Fail(T("الاختبار غير موجود", "Quiz not found"));
        if (!IsEnrolled(a.StudentId, quiz.CourseId)) return Fail(T("لست مسجّلاً في هذه المادة", "You are not enrolled in this course"));
        var now = DateTime.Now;
        if (now < quiz.StartDate) return Fail(T("انتهت فترة الاختبار", "The quiz is not open"));
        if (HasAttempted(a.QuizId, a.StudentId)) return Fail(T("تم تسليم هذا الاختبار مسبقاً", "This quiz has already been submitted"));

        // The server-side draft holds the real start time, so a caller can't claim a later start to gain time.
        bool hasDraft = _drafts.TryGetValue((a.QuizId, a.StudentId), out var draft);
        if (hasDraft) a.StartedAt = draft!.StartedAt;
        else if (a.StartedAt > now || a.StartedAt < quiz.StartDate.AddMinutes(-1)) a.StartedAt = now;

        bool late = now > AttemptDeadline(quiz, a.StartedAt);
        if (late)
        {
            // Without a server draft there is no trustworthy start time or answer set to grade.
            if (!hasDraft) return Fail(now > quiz.EndDate + SubmitGrace
                ? T("انتهت فترة الاختبار", "The quiz window has closed")
                : T("انتهى وقت محاولتك — لم يُقبل التسليم", "Your attempt time is over — the submission was not accepted"));
            a.Answers = new(draft!.Answers);   // ignore whatever the late request carries
        }

        a.Answers ??= new();
        a.TotalQuestions = quiz.Questions.Count;
        a.Score = ScoreAnswers(quiz, a.Answers);
        a.SubmittedAt = now;

        if (!TrySave(() => _attempts.Add(a), T("تعذّر حفظ إجاباتك — لم يتم التسليم، حاول مرة أخرى",
                "Your answers could not be saved — the quiz was not submitted, please try again"))) return false;
        Notify(late
            ? T($"انتهى الوقت، وتم تسليم إجاباتك المحفوظة ✓ نتيجتك: {a.Score}/{a.TotalQuestions}",
                $"Time is up — your saved answers were submitted ✓ Score: {a.Score}/{a.TotalQuestions}")
            : T($"تم تسليم الاختبار ✓ نتيجتك: {a.Score}/{a.TotalQuestions}",
                $"Quiz submitted ✓ Score: {a.Score}/{a.TotalQuestions}"));
        Notify_State();
        return true;
    }

    public double GetClassAverage(int quizId)
    {
        var atts = _attempts.GetForQuiz(quizId);
        return atts.Any() ? Math.Round(atts.Average(a => a.Percentage), 1) : 0;
    }

    public int ActiveQuizCountForCurrentStudent() => GetActiveUntakenQuizzes().Count;

    /// <summary>Active quizzes in the student's courses that they have not submitted yet (read fresh from the DB).</summary>
    public List<Quiz> GetActiveUntakenQuizzes() =>
        OpenQuizzesForCurrentStudent().Where(q => q.IsActive).ToList();

    /// <summary>Active and upcoming quizzes for the current student, soonest first.</summary>
    public List<Quiz> GetUpcomingQuizzesForCurrentStudent() =>
        OpenQuizzesForCurrentStudent().OrderBy(q => q.IsActive ? q.EndDate : q.StartDate).ToList();

    // Three queries in total, whatever the number of quizzes (previously one HasAttempted query per quiz).
    private IEnumerable<Quiz> OpenQuizzesForCurrentStudent()
    {
        if (CurrentUser?.Role != UserRole.Student) return Enumerable.Empty<Quiz>();
        int sid = CurrentUser.Id;
        var courseIds = _enrollments.GetForStudent(sid).Select(e => e.CourseId).ToHashSet();
        var taken = _attempts.GetForStudent(sid).Select(a => a.QuizId).ToHashSet();
        return _quizzes.GetAll().Where(q => courseIds.Contains(q.CourseId) && !q.IsExpired && !taken.Contains(q.Id));
    }

    // ── Users ──
    public List<AppUser> GetStudents() => Users.Where(u => u.Role == UserRole.Student).OrderBy(u => u.Name).ToList();
    public List<AppUser> GetTeachers() => Users.Where(u => u.Role == UserRole.Teacher).OrderBy(u => u.Name).ToList();
    public bool UsernameExists(string username) => !string.IsNullOrWhiteSpace(username) && _users.UsernameExists(username.Trim());

    public bool AddUser(AppUser u)
    {
        ArgumentNullException.ThrowIfNull(u);
        if (!IsAdmin) return Fail("إضافة المستخدمين للمدير فقط");
        u.Username = u.Username?.Trim() ?? "";
        u.Name = u.Name?.Trim() ?? "";
        if (u.Name.Length == 0 || u.Name.Length > MaxNameLength) return Fail("الاسم مطلوب ولا يتجاوز 200 حرف");
        if (u.Username.Length is 0 or > MaxUsernameLength || u.Username.Any(char.IsWhiteSpace))
            return Fail("اسم المستخدم مطلوب، بدون مسافات، ولا يتجاوز 100 حرف");
        if (string.IsNullOrEmpty(u.Password) || u.Password.Length < MinPasswordLength)
            return Fail($"كلمة المرور {MinPasswordLength} أحرف على الأقل");
        if (!Enum.IsDefined(u.Role)) return Fail("دور غير صالح");
        if (UsernameExists(u.Username)) return Fail("اسم المستخدم موجود مسبقاً");

        u.CreatedAt = DateTime.Now;
        u.Password = _hasher.Hash(u.Password);
        if (!TrySave(() => _users.Add(u), "تعذّر حفظ المستخدم")) return false;
        Notify($"تمت إضافة المستخدم: {u.Name}");
        Notify_State();
        return true;
    }

    public bool DeleteUser(int id)
    {
        if (!IsAdmin) return Fail("حذف المستخدمين للمدير فقط");
        if (CurrentUser?.Id == id) return Fail("لا يمكنك حذف حسابك الحالي");
        if (!TrySave(() => _users.Delete(id), "تعذّر حذف المستخدم")) return false;
        Notify("تم حذف المستخدم", "warning");
        Notify_State();
        return true;
    }

    // ── Enrollments ──
    public bool IsEnrolled(int sid, int courseId) => Enrollments.Any(e => e.StudentId == sid && e.CourseId == courseId);
    public int EnrolledCount(int courseId) => Enrollments.Count(e => e.CourseId == courseId);

    public void ToggleEnrollment(int sid, int courseId)
    {
        if (!IsAdmin) { Fail("إدارة التسجيل للمدير فقط"); return; }
        if (GetCourse(courseId) == null || !Users.Any(u => u.Id == sid && u.Role == UserRole.Student)) { Fail("طالب أو مادة غير صالحة"); return; }
        bool ok = IsEnrolled(sid, courseId)
            ? TrySave(() => _enrollments.Remove(sid, courseId), "تعذّر إلغاء التسجيل")
            : TrySave(() => _enrollments.Add(new StudentCourse { StudentId = sid, CourseId = courseId, EnrolledAt = DateTime.Now }), "تعذّر التسجيل");
        if (ok) Notify_State();
    }

    // ── Quiz drafts (in-memory auto-save, keyed by quiz + student) ──
    // Static so a draft (and its start time) survives a page refresh, which creates a new scoped AppState.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), QuizAttempt> _drafts = new();

    // Drafts always belong to the logged-in student; the student id is never taken from the caller.
    private int? DraftOwnerId => CurrentUser?.Role == UserRole.Student ? CurrentUser.Id : null;

    /// <summary>The current student's draft, started now if there is none. Non-students get a throwaway draft that is not stored.</summary>
    public QuizAttempt GetOrStartDraft(int quizId, int totalQuestions)
    {
        QuizAttempt New(int sid) => new() { QuizId = quizId, StudentId = sid, TotalQuestions = totalQuestions, StartedAt = DateTime.Now };
        return DraftOwnerId is int sid ? _drafts.GetOrAdd((quizId, sid), _ => New(sid)) : New(0);
    }

    /// <summary>Stores the current student's latest answers. Refused (false) after the attempt's deadline, so a late submit only grades on-time answers.</summary>
    public bool SaveDraft(int quizId, Dictionary<int, string> answers)
    {
        if (answers == null || DraftOwnerId is not int sid || !_drafts.TryGetValue((quizId, sid), out var d)) return false;
        var quiz = GetQuiz(quizId);
        if (quiz == null || DateTime.Now > AttemptDeadline(quiz, d.StartedAt)) return false;
        d.Answers = new(answers);
        return true;
    }

    public void ClearDraft(int quizId)
    {
        if (DraftOwnerId is int sid) _drafts.TryRemove((quizId, sid), out _);
    }

    // ── Announcements ──
    public List<Announcement> GetAnnouncements(int? courseId = null)
    {
        var mine = GetCoursesForCurrentUser().Select(c => c.Id).ToList();
        if (courseId.HasValue && !mine.Contains(courseId.Value)) return new();
        return _announcements.GetForCourses(courseId.HasValue ? new List<int> { courseId.Value } : mine);
    }

    /// <summary>Admins manage every course; teachers manage the courses they teach.</summary>
    public bool CanManageCourse(int courseId) => CurrentUser?.Role switch
    {
        UserRole.Admin => true,
        UserRole.Teacher => GetCourse(courseId)?.TeacherId == CurrentUser.Id,
        _ => false
    };

    public bool CanManageAnnouncements(int courseId) => CanManageCourse(courseId);

    public bool AddAnnouncement(Announcement a)
    {
        ArgumentNullException.ThrowIfNull(a);
        if (CurrentUser == null || !CanManageAnnouncements(a.CourseId)) return Fail("لا تملك صلاحية النشر في هذه المادة");
        a.Title = a.Title?.Trim() ?? "";
        a.Content = a.Content?.Trim() ?? "";
        if (a.Title.Length == 0 || a.Title.Length > MaxNameLength) return Fail("عنوان الإعلان مطلوب ولا يتجاوز 200 حرف");
        if (a.Content.Length == 0 || a.Content.Length > MaxAnnouncementLength) return Fail("محتوى الإعلان مطلوب ولا يتجاوز 4000 حرف");
        a.CreatedById = CurrentUser.Id;
        a.CreatedAt = DateTime.Now;
        if (!TrySave(() => _announcements.Add(a), "تعذّر نشر الإعلان")) return false;
        Notify($"تم نشر الإعلان: {a.Title} 📢");
        Notify_State();
        return true;
    }

    public void DeleteAnnouncement(int id)
    {
        var a = _announcements.GetById(id);
        if (a == null || !CanManageAnnouncements(a.CourseId)) { Fail("لا تملك صلاحية حذف هذا الإعلان"); return; }
        if (!TrySave(() => _announcements.Delete(id), "تعذّر حذف الإعلان")) return;
        Notify("تم حذف الإعلان", "warning");
        Notify_State();
    }

    // ── Sections ──
    public List<Section> GetSectionsForCourse(int courseId) => _sections.GetForCourse(courseId);
    public List<Section> GetAllSections() => _sections.GetAll();

    public bool AddSection(Section s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!IsAdmin) return Fail("إدارة الشُّعب للمدير فقط");
        s.SectionName = s.SectionName?.Trim() ?? "";
        s.AcademicYear = s.AcademicYear?.Trim() ?? "";
        if (GetCourse(s.CourseId) == null) return Fail("اختر المادة");
        if (!Users.Any(u => u.Id == s.TeacherId && u.Role == UserRole.Teacher)) return Fail("اختر معلماً صحيحاً");
        if (s.SectionNumber is < 1 or > 99) return Fail("رقم الشعبة بين 1 و99");
        if (!System.Text.RegularExpressions.Regex.IsMatch(s.AcademicYear, @"^\d{4}/\d{4}$")) return Fail("العام الأكاديمي بالصيغة 2026/2027");
        if (s.SectionName.Length > MaxNameLength) return Fail("اسم الشعبة طويل جداً");
        if (_sections.GetForCourse(s.CourseId).Any(x => x.SectionNumber == s.SectionNumber && x.AcademicYear == s.AcademicYear))
            return Fail($"الشعبة {s.SectionNumber} موجودة مسبقاً لهذا العام");
        if (!TrySave(() => _sections.Add(s), "تعذّر حفظ الشعبة")) return false;
        Notify($"تمت إضافة الشعبة {s.SectionNumber}");
        Notify_State();
        return true;
    }

    public void DeleteSection(int id)
    {
        if (!IsAdmin) return;
        if (!TrySave(() => _sections.Delete(id), "تعذّر حذف الشعبة")) return;
        Notify("تم حذف الشعبة", "warning");
        Notify_State();
    }

    /// <summary>Puts the student in the section (one section per course) and enrolls them in the course if needed.</summary>
    public void EnrollStudentInSection(int studentId, int sectionId)
    {
        if (!IsAdmin) return;
        var section = _sections.GetById(sectionId);
        if (section == null || !Users.Any(u => u.Id == studentId && u.Role == UserRole.Student)) { Fail("طالب أو شعبة غير صالحة"); return; }
        bool ok = TrySave(() =>
        {
            if (!_enrollments.Exists(studentId, section.CourseId))
                _enrollments.Add(new StudentCourse { StudentId = studentId, CourseId = section.CourseId, EnrolledAt = DateTime.Now });
            _sections.EnrollStudent(studentId, sectionId);
        }, "تعذّر تحديث الشعبة");
        if (ok) Notify_State();
    }

    /// <summary>studentId → section, for the students of a course that have one.</summary>
    public Dictionary<int, Section> GetStudentSectionMap(int courseId)
    {
        var sections = _sections.GetForCourse(courseId).ToDictionary(s => s.Id);
        return _sections.GetMembershipsForCourse(courseId)
            .Where(m => sections.ContainsKey(m.SectionId))
            .GroupBy(m => m.StudentId)
            .ToDictionary(g => g.Key, g => sections[g.First().SectionId]);
    }

    /// <summary>sectionId → number of students, across all courses, in one query.</summary>
    public Dictionary<int, int> GetSectionStudentCounts() =>
        _sections.GetAllMemberships().GroupBy(m => m.SectionId).ToDictionary(g => g.Key, g => g.Count());

    // ── AI analytics ──
    private readonly AIAnalyticsEngine _aiEngine = new();

    /// <summary>Runs all seven analytics algorithms over a course's quizzes, attempts and students.</summary>
    public AIAnalyticsReport RunAIAnalytics(int courseId)
    {
        var course = GetCourse(courseId);
        if (course == null || !CanManageCourse(courseId))
            return new AIAnalyticsReport { CourseId = courseId, CourseTitle = course?.Title ?? "", GeneratedAt = DateTime.Now };

        var quizzes = _quizzes.GetForCourse(courseId);
        var attempts = _attempts.GetForQuizzes(quizzes.Select(q => q.Id));
        // Enrolled students plus anyone who attempted (e.g. later unenrolled) so no result is dropped.
        var studentIds = _enrollments.GetForCourse(courseId).Select(e => e.StudentId)
            .Union(attempts.Select(a => a.StudentId)).ToHashSet();
        var students = _users.GetAll().Where(u => u.Role == UserRole.Student && studentIds.Contains(u.Id)).ToList();

        return _aiEngine.Analyze(courseId, course.Title, quizzes, attempts, students);
    }

    // ── Analytics ──
    public QuizAnalytics GetQuizAnalytics(int quizId)
    {
        var quiz = GetQuiz(quizId);
        var atts = _attempts.GetForQuiz(quizId);
        var a = new QuizAnalytics
        {
            QuizId = quizId,
            QuizTitle = quiz?.Title ?? "",
            TotalEnrolled = quiz == null ? 0 : EnrolledCount(quiz.CourseId),
            TotalAttempted = atts.Count,
            GradeDistribution = new()
            {
                ["A (90+)"] = 0, ["B (80-89)"] = 0, ["C (70-79)"] = 0, ["D (50-69)"] = 0, ["F (<50)"] = 0
            }
        };
        if (quiz == null || !atts.Any()) return a;

        a.AverageScore = Math.Round(atts.Average(x => x.Percentage), 1);
        a.AverageTimeMinutes = Math.Round(atts.Average(x => x.TimeSpentMinutes), 1);
        a.MinScore = atts.Min(x => x.Percentage);
        a.MaxScore = atts.Max(x => x.Percentage);
        a.PassCount = atts.Count(x => x.Percentage >= 50);
        a.FailCount = atts.Count - a.PassCount;

        foreach (var x in atts)
        {
            var key = x.Percentage switch
            {
                >= 90 => "A (90+)", >= 80 => "B (80-89)", >= 70 => "C (70-79)", >= 50 => "D (50-69)", _ => "F (<50)"
            };
            a.GradeDistribution[key]++;
        }

        for (int i = 0; i < quiz.Questions.Count; i++)
        {
            var q = quiz.Questions[i];
            var answered = atts.Where(x => x.Answers.ContainsKey(i)).Select(x => x.Answers[i]).ToList();
            var wrong = answered.Where(ans => ans != q.CorrectAnswer).GroupBy(ans => ans)
                                .OrderByDescending(g => g.Count()).FirstOrDefault();
            a.QuestionStats.Add(new QuestionStat
            {
                QuestionIndex = i,
                QuestionText = q.Text,
                CorrectAnswer = q.CorrectAnswer,
                TotalAnswered = answered.Count,
                CorrectCount = answered.Count(ans => ans == q.CorrectAnswer),
                WrongCount = answered.Count(ans => ans != q.CorrectAnswer),
                MostChosenWrongOption = wrong?.Key ?? "",
                MostChosenWrongCount = wrong?.Count() ?? 0
            });
        }
        return a;
    }

    /// <summary>Score answers keyed by question index (0-based).</summary>
    public static int ScoreAnswers(Quiz quiz, Dictionary<int, string> answers) =>
        quiz.Questions.Where((q, i) => answers.TryGetValue(i, out var ans) && ans == q.CorrectAnswer).Count();

    private static FileType DetectFileType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => FileType.PDF,
        ".ppt" or ".pptx" => FileType.PPT,
        ".doc" or ".docx" => FileType.Word,
        _ => FileType.Other
    };

    private void Notify_State() => OnChange?.Invoke();
}
