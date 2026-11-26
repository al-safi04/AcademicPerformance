using AcademicPerformance.Application.Services;
using AcademicPerformance.Domain.Entities;
using AcademicPerformance.Domain.Enums;
using AcademicPerformance.Domain.Interfaces;
using System.Globalization;
using FluentAssertions;
using Moq;

namespace AcademicPerformance.Tests;

public class AppStateTests : IDisposable
{
    private readonly UiCulture _culture = new("ar-JO");
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ICourseRepository> _courses = new();
    private readonly Mock<IFileRepository> _files = new();
    private readonly Mock<IEnrollmentRepository> _enrollments = new();
    private readonly Mock<IQuizRepository> _quizzes = new();
    private readonly Mock<IAttemptRepository> _attempts = new();
    private readonly Mock<IAnnouncementRepository> _announcements = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly Mock<ISectionRepository> _sections = new();
    private readonly Mock<IDocumentTextExtractor> _extractor = new();
    private readonly TestClock _clock = new();
    private readonly LoginThrottle _throttle;
    private readonly ClientLoginThrottle _clientThrottle;
    private const int ClientMaxFailures = 8;

    private readonly AppUser _admin = new() { Id = 1, Name = "مدير", Username = "admin", Password = "HASH", Role = UserRole.Admin };
    private readonly AppUser _teacher = new() { Id = 2, Name = "معلم", Username = "teacher", Password = "HASH", Role = UserRole.Teacher };
    private readonly AppUser _student = new() { Id = 3, Name = "طالب", Username = "student", Password = "HASH", Role = UserRole.Student };
    private readonly AppUser _student2 = new() { Id = 4, Name = "طالب ٢", Username = "student2", Password = "HASH", Role = UserRole.Student };

    // Backing "tables" so writes are visible to later reads (AppState drops its caches after every change).
    private readonly List<CourseModel> _courseTable = new();
    private readonly List<StudentCourse> _enrollmentTable = new();

    public AppStateTests()
    {
        _throttle = new LoginThrottle(_clock);
        _clientThrottle = new ClientLoginThrottle(ClientMaxFailures, TimeSpan.FromMinutes(15), _clock);
        _users.Setup(r => r.GetAll()).Returns(() => new List<AppUser> { _admin, _teacher, _student });
        _users.Setup(r => r.GetByUsername("admin")).Returns(_admin);
        _users.Setup(r => r.GetByUsername("student")).Returns(_student);
        _users.Setup(r => r.GetByUsername("student2")).Returns(_student2);
        _courses.Setup(r => r.GetAll()).Returns(() => _courseTable.ToList());
        _courses.Setup(r => r.Add(It.IsAny<CourseModel>())).Callback<CourseModel>(c => _courseTable.Add(c));
        _enrollments.Setup(r => r.GetAll()).Returns(() => _enrollmentTable.ToList());
        _quizzes.Setup(r => r.GetAll()).Returns(() => new List<Quiz>());
        _hasher.Setup(h => h.Verify("123", "HASH")).Returns(true);
    }

    public void Dispose() => _culture.Dispose();

    private AppState CreateState() => new(
        _users.Object, _courses.Object, _files.Object, _enrollments.Object, _quizzes.Object, _attempts.Object,
        _announcements.Object, _hasher.Object, _sections.Object, _extractor.Object, _throttle, clientThrottle: _clientThrottle);

    private AppState FromClient(string ip) { var s = CreateState(); s.ClientKey = ip; return s; }

    /// <summary>One wrong password per username, across many usernames (password spraying).</summary>
    private void Spray(string ip, int count)
    {
        for (int i = 0; i < count; i++) FromClient(ip).Login($"user{i}", "wrong").Should().BeFalse();
    }

    private AppState LoggedIn(string username)
    {
        var state = CreateState();
        state.Login(username, "123").Should().BeTrue();
        return state;
    }

    // ── Login ──

    [Fact]
    public void LoginTest_CorrectCredentials_ReturnsTrueAndSetsCurrentUser()
    {
        var state = CreateState();

        var ok = state.Login("admin", "123");

        ok.Should().BeTrue();
        state.CurrentUser.Should().BeSameAs(_admin);
    }

    [Fact]
    public void LoginFailTest_WrongPassword_ReturnsFalseAndLeavesUserNull()
    {
        _hasher.Setup(h => h.Verify("wrong", "HASH")).Returns(false);
        var state = CreateState();

        var ok = state.Login("admin", "wrong");

        ok.Should().BeFalse();
        state.CurrentUser.Should().BeNull();
    }

    [Fact]
    public void LoginFailTest_UnknownUser_ReturnsFalseAfterDummyVerify()
    {
        _hasher.Setup(h => h.DummyHash).Returns("DUMMY");
        _hasher.Setup(h => h.Verify("123", "DUMMY")).Returns(true); // even a "match" must not log anyone in
        var state = CreateState();

        state.Login("nobody", "123").Should().BeFalse();
        state.CurrentUser.Should().BeNull();
        _hasher.Verify(h => h.Verify("123", "DUMMY"), Times.Once);
    }

    [Theory]
    [InlineData("", "123")]
    [InlineData("   ", "123")]
    [InlineData("admin", "")]
    public void LoginFailTest_BlankInput_ReturnsFalseWithoutQuerying(string username, string password)
    {
        var state = CreateState();

        state.Login(username, password).Should().BeFalse();
        _users.Verify(r => r.GetByUsername(It.IsAny<string>()), Times.Never);
    }

    // ── Lockout ──

    private void FailLogins(string username, int times)
    {
        var state = CreateState();
        for (int i = 0; i < times; i++) state.Login(username, "wrong").Should().BeFalse();
    }

    [Fact]
    public void Login_AfterFiveFailures_IsLockedInEveryCircuitEvenWithCorrectPassword()
    {
        FailLogins("admin", LoginThrottle.MaxFailures);
        var otherTab = CreateState();

        otherTab.Login("admin", "123").Should().BeFalse();
        otherTab.CurrentUser.Should().BeNull();
        otherTab.LoginLockoutRemaining("ADMIN").Should().NotBeNull(); // usernames are case-insensitive
        _hasher.Verify(h => h.Verify("123", "HASH"), Times.Never);    // locked attempts aren't even checked
    }

    [Fact]
    public void Login_AfterLockoutExpires_SucceedsAgain()
    {
        FailLogins("admin", LoginThrottle.MaxFailures);
        _clock.Advance(LoginThrottle.LockoutDuration + TimeSpan.FromSeconds(1));
        var state = CreateState();

        state.LoginLockoutRemaining("admin").Should().BeNull();
        state.Login("admin", "123").Should().BeTrue();
    }

    [Fact]
    public void Login_Success_ResetsTheFailureCount()
    {
        FailLogins("admin", LoginThrottle.MaxFailures - 1);
        LoggedIn("admin");
        FailLogins("admin", LoginThrottle.MaxFailures - 1);

        CreateState().LoginLockoutRemaining("admin").Should().BeNull();
    }

    // ── Password policy ──

    private AppUser NewUser(string password) =>
        new() { Name = "مستخدم جديد", Username = "newuser", Password = password, Role = UserRole.Student };

    [Fact]
    public void AddUser_PasswordShorterThanMinimum_IsRejectedAndNotSaved()
    {
        var state = LoggedIn("admin");

        state.AddUser(NewUser(new string('x', AppState.MinPasswordLength - 1))).Should().BeFalse();
        _users.Verify(r => r.Add(It.IsAny<AppUser>()), Times.Never);
    }

    [Fact]
    public void AddUser_PasswordOfMinimumLength_IsHashedAndSaved()
    {
        var password = new string('x', AppState.MinPasswordLength);
        _hasher.Setup(h => h.Hash(password)).Returns("NEWHASH");
        var state = LoggedIn("admin");
        var user = NewUser(password);

        state.AddUser(user).Should().BeTrue();
        user.Password.Should().Be("NEWHASH");
        _users.Verify(r => r.Add(user), Times.Once);
    }

    // ── Session expiry ──

    [Fact]
    public void RestoreUser_SessionYoungerThanLifetime_LogsTheUserIn()
    {
        _users.Setup(r => r.GetById(_student.Id)).Returns(_student);
        var issued = DateTime.UtcNow - AppState.SessionLifetime + TimeSpan.FromMinutes(5);
        var state = CreateState();

        state.RestoreUser(_student.Id, issued).Should().BeTrue();
        state.CurrentUser.Should().BeSameAs(_student);
        state.SessionIssuedAtUtc.Should().Be(issued); // a refresh doesn't extend the session
    }

    [Fact]
    public void RestoreUser_SessionOlderThanLifetime_StaysLoggedOut()
    {
        _users.Setup(r => r.GetById(_student.Id)).Returns(_student);
        var state = CreateState();

        state.RestoreUser(_student.Id, DateTime.UtcNow - AppState.SessionLifetime - TimeSpan.FromMinutes(1)).Should().BeFalse();
        state.CurrentUser.Should().BeNull();
    }

    [Fact]
    public void EndSessionIfExpired_InAnOpenTab_LogsOutWithAMessageOnlyAfterTheLifetime()
    {
        var state = LoggedIn("student");
        var issued = state.SessionIssuedAtUtc!.Value;

        state.EndSessionIfExpired(issued + AppState.SessionLifetime).Should().BeFalse();
        state.CurrentUser.Should().NotBeNull();

        CaptureToast(state, () => state.EndSessionIfExpired(issued + AppState.SessionLifetime + TimeSpan.FromSeconds(1)).Should().BeTrue())
            .Should().Be("انتهت الجلسة، يرجى تسجيل الدخول مرة أخرى");
        state.CurrentUser.Should().BeNull();
        state.SessionIssuedAtUtc.Should().BeNull();
        state.EndSessionIfExpired(DateTime.MaxValue).Should().BeFalse();   // already logged out
    }

    [Fact]
    public void Logout_ClearsUserAndSessionTime()
    {
        var state = LoggedIn("student");
        state.SessionIssuedAtUtc.Should().NotBeNull();

        state.Logout();

        state.CurrentUser.Should().BeNull();
        state.SessionIssuedAtUtc.Should().BeNull();
    }

    // ── Lazy loading ──

    [Fact]
    public void Constructor_DoesNotLoadData_UntilFirstUse()
    {
        var state = CreateState();
        _users.Verify(r => r.GetAll(), Times.Never);
        _courses.Verify(r => r.GetAll(), Times.Never);

        _ = state.Courses;
        _ = state.Courses;

        _courses.Verify(r => r.GetAll(), Times.Once);
    }

    // ── Courses ──

    [Fact]
    public void AddCourseTest_AddedCourse_AppearsInGetCoursesForCurrentUser()
    {
        var state = LoggedIn("admin");
        var course = new CourseModel { Title = "هندسة البرمجيات", Code = "901401", TeacherId = _teacher.Id };

        var ok = state.AddCourse(course);

        ok.Should().BeTrue();
        state.GetCoursesForCurrentUser().Should().ContainSingle(c => c.Code == "901401");
        _courses.Verify(r => r.Add(course), Times.Once);
    }

    [Fact]
    public void AddCourseTest_NonAdmin_IsRejectedAndNotSaved()
    {
        var state = LoggedIn("student");

        state.AddCourse(new CourseModel { Title = "مادة", Code = "X1", TeacherId = _teacher.Id }).Should().BeFalse();
        _courses.Verify(r => r.Add(It.IsAny<CourseModel>()), Times.Never);
    }

    [Fact]
    public void AddCourseTest_DatabaseFailure_ReturnsFalseInsteadOfThrowing()
    {
        _courses.Setup(r => r.Add(It.IsAny<CourseModel>())).Throws(new InvalidOperationException("db down"));
        var state = LoggedIn("admin");
        string? toast = null;
        state.OnNotify += n => toast = n.Message;

        var ok = state.AddCourse(new CourseModel { Title = "مادة", Code = "X2", TeacherId = _teacher.Id });

        ok.Should().BeFalse();
        toast.Should().Be("تعذّر حفظ المادة");
    }

    // ── HasAttempted ──

    [Fact]
    public void HasAttemptedTest_DelegatesToRepository()
    {
        _attempts.Setup(r => r.HasAttempted(10, 3)).Returns(true);
        _attempts.Setup(r => r.HasAttempted(11, 3)).Returns(false);
        var state = CreateState();

        state.HasAttempted(10, 3).Should().BeTrue();
        state.HasAttempted(11, 3).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(10, 0)]
    [InlineData(-1, -1)]
    public void HasAttemptedTest_InvalidIds_ReturnFalseWithoutQuerying(int quizId, int studentId)
    {
        var state = CreateState();

        state.HasAttempted(quizId, studentId).Should().BeFalse();
        _attempts.Verify(r => r.HasAttempted(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    // ── SubmitAttempt validation ──

    private Quiz ActiveQuiz(int id = 10) => new()
    {
        Id = id, CourseId = 5, Title = "اختبار", DurationMinutes = 20,
        StartDate = DateTime.Now.AddHours(-1), EndDate = DateTime.Now.AddHours(1),
        Questions = Enumerable.Range(0, 4).Select(i => new QuizQuestion
        { Text = $"س{i}", Options = new() { "A", "B" }, CorrectAnswer = "A" }).ToList()
    };

    [Fact]
    public void SubmitAttempt_RecomputesScoreOnServer()
    {
        var quiz = ActiveQuiz();
        _quizzes.Setup(r => r.GetById(quiz.Id)).Returns(quiz);
        _enrollmentTable.Add(new StudentCourse { StudentId = _student.Id, CourseId = quiz.CourseId });
        var state = LoggedIn("student");
        var attempt = new QuizAttempt
        {
            QuizId = quiz.Id, StudentId = _student.Id, StartedAt = DateTime.Now.AddMinutes(-5),
            Score = 4, // forged: only two answers are correct
            Answers = new() { [0] = "A", [1] = "A", [2] = "B", [3] = "B" }
        };

        state.SubmitAttempt(attempt).Should().BeTrue();

        attempt.Score.Should().Be(2);
        attempt.TotalQuestions.Should().Be(4);
        _attempts.Verify(r => r.Add(attempt), Times.Once);
    }

    [Fact]
    public void SubmitAttempt_AlreadyAttempted_IsRejected()
    {
        var quiz = ActiveQuiz();
        _quizzes.Setup(r => r.GetById(quiz.Id)).Returns(quiz);
        _attempts.Setup(r => r.HasAttempted(quiz.Id, _student.Id)).Returns(true);
        _enrollmentTable.Add(new StudentCourse { StudentId = _student.Id, CourseId = quiz.CourseId });
        var state = LoggedIn("student");

        state.SubmitAttempt(new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id }).Should().BeFalse();
        _attempts.Verify(r => r.Add(It.IsAny<QuizAttempt>()), Times.Never);
    }

    [Fact]
    public void SubmitAttempt_ForAnotherStudent_IsRejected()
    {
        var state = LoggedIn("student");

        state.SubmitAttempt(new QuizAttempt { QuizId = 10, StudentId = 99 }).Should().BeFalse();
        _attempts.Verify(r => r.Add(It.IsAny<QuizAttempt>()), Times.Never);
    }

    // ── Per-attempt duration ──

    private AppState StudentReadyFor(Quiz quiz)
    {
        _quizzes.Setup(r => r.GetById(quiz.Id)).Returns(quiz);
        _enrollmentTable.Add(new StudentCourse { StudentId = _student.Id, CourseId = quiz.CourseId });
        return LoggedIn("student");
    }

    [Fact]
    public void SubmitAttempt_AfterDurationPlusGrace_IsRejected()
    {
        var quiz = ActiveQuiz(id: 21); // 20 minutes; the window itself is still open
        var state = StudentReadyFor(quiz);
        var late = new QuizAttempt
        {
            QuizId = quiz.Id, StudentId = _student.Id,
            StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes) - AppState.AttemptGrace - TimeSpan.FromSeconds(5)
        };

        state.SubmitAttempt(late).Should().BeFalse();
        _attempts.Verify(r => r.Add(It.IsAny<QuizAttempt>()), Times.Never);
    }

    [Fact]
    public void SubmitAttempt_WithinGrace_IsAccepted()
    {
        var quiz = ActiveQuiz(id: 22);
        var state = StudentReadyFor(quiz);
        var justLate = new QuizAttempt
        {
            QuizId = quiz.Id, StudentId = _student.Id,
            StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes).AddSeconds(-10)
        };

        state.SubmitAttempt(justLate).Should().BeTrue();
    }

    [Fact]
    public void SubmitAttempt_UsesServerDraftStart_NotTheSubmittedOne()
    {
        var quiz = ActiveQuiz(id: 23);
        var state = StudentReadyFor(quiz);
        var draft = state.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        draft.StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes - 5); // really started 25 minutes ago
        try
        {
            var forged = new QuizAttempt
            {
                QuizId = quiz.Id, StudentId = _student.Id, StartedAt = DateTime.Now,
                Answers = new() { [0] = "A", [1] = "A", [2] = "A", [3] = "A" }
            };

            // Treated as late: finalized from the (empty) server draft, not the forged start time and answers.
            state.SubmitAttempt(forged).Should().BeTrue();
            forged.StartedAt.Should().Be(draft.StartedAt);
            forged.Score.Should().Be(0);
        }
        finally { state.ClearDraft(quiz.Id); } // drafts are static; don't leak into other tests
    }

    // ── Late submission (S5) ──

    private static readonly Dictionary<int, string> AllCorrect = new() { [0] = "A", [1] = "A", [2] = "A", [3] = "A" };

    [Fact]
    public void SubmitAttempt_OnTimeWithDraft_GradesTheSubmittedAnswersAsBefore()
    {
        var quiz = ActiveQuiz(id: 31);
        var state = StudentReadyFor(quiz);
        state.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        try
        {
            state.SaveDraft(quiz.Id, new() { [0] = "A" }).Should().BeTrue();
            var attempt = new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id, Answers = new(AllCorrect) };

            state.SubmitAttempt(attempt).Should().BeTrue();
            attempt.Score.Should().Be(4);   // the fresh answers, not the older draft
        }
        finally { state.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void SubmitAttempt_Late_IsGradedWithAnswersSavedBeforeTheDeadline()
    {
        var quiz = ActiveQuiz(id: 32);
        var state = StudentReadyFor(quiz);
        var draft = state.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        string? toast = null;
        state.OnNotify += n => toast = n.Message;
        try
        {
            state.SaveDraft(quiz.Id, new() { [0] = "A", [1] = "A", [2] = "B" }).Should().BeTrue(); // on time
            draft.StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes) - AppState.AttemptGrace - TimeSpan.FromMinutes(1);
            var late = new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id, Answers = new(AllCorrect) };

            state.SubmitAttempt(late).Should().BeTrue();

            late.Score.Should().Be(2);   // graded from the saved draft, not the 4/4 the late request carried
            late.Answers.Should().HaveCount(3);
            toast.Should().Contain("انتهى الوقت، وتم تسليم إجاباتك المحفوظة");
            _attempts.Verify(r => r.Add(late), Times.Once);
        }
        finally { state.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void SaveDraft_AfterTheDeadline_IsRefused()
    {
        var quiz = ActiveQuiz(id: 33);
        var state = StudentReadyFor(quiz);
        var draft = state.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        try
        {
            state.SaveDraft(quiz.Id, new() { [0] = "B" }).Should().BeTrue();
            draft.StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes) - AppState.AttemptGrace - TimeSpan.FromSeconds(1);

            state.SaveDraft(quiz.Id, AllCorrect).Should().BeFalse();
            draft.Answers.Should().BeEquivalentTo(new Dictionary<int, string> { [0] = "B" });
        }
        finally { state.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void SubmitAttempt_LateWithNoAutoSaves_IsFinalizedWithZero()
    {
        var quiz = ActiveQuiz(id: 34);
        var state = StudentReadyFor(quiz);
        var draft = state.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        draft.StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes) - AppState.AttemptGrace - TimeSpan.FromMinutes(1);
        try
        {
            var late = new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id, Answers = new(AllCorrect) };

            state.SubmitAttempt(late).Should().BeTrue();
            late.Score.Should().Be(0);
            late.Answers.Should().BeEmpty();
        }
        finally { state.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void SubmitAttempt_LateMessage_FollowsTheUiLanguage()
    {
        var quiz = ActiveQuiz(id: 35);
        var state = StudentReadyFor(quiz);
        CultureInfo.CurrentUICulture = new CultureInfo("en");
        var draft = state.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        draft.StartedAt = DateTime.Now.AddMinutes(-quiz.DurationMinutes) - AppState.AttemptGrace - TimeSpan.FromMinutes(1);
        string? toast = null;
        state.OnNotify += n => toast = n.Message;
        try
        {
            state.SubmitAttempt(new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id }).Should().BeTrue();
            toast.Should().Contain("your saved answers were submitted");
        }
        finally { state.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void SubmitAttempt_OnTimeMessage_FollowsTheUiLanguage()
    {
        var quiz = ActiveQuiz(id: 36);
        var state = StudentReadyFor(quiz);
        CultureInfo.CurrentUICulture = new CultureInfo("en");
        string? toast = null;
        state.OnNotify += n => toast = n.Message;

        state.SubmitAttempt(new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id }).Should().BeTrue();
        toast.Should().StartWith("Quiz submitted");
    }

    // ── Acting on behalf of another user ──

    [Fact]
    public void SaveDraft_OnlyEverTouchesTheLoggedInStudentsOwnDraft()
    {
        var quiz = ActiveQuiz(id: 41);
        var victim = StudentReadyFor(quiz);
        var victimDraft = victim.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        _enrollmentTable.Add(new StudentCourse { StudentId = _student2.Id, CourseId = quiz.CourseId });
        var other = LoggedIn("student2");
        try
        {
            victim.SaveDraft(quiz.Id, new() { [0] = "B" }).Should().BeTrue();

            var otherDraft = other.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
            other.SaveDraft(quiz.Id, AllCorrect).Should().BeTrue();
            other.ClearDraft(quiz.Id);

            otherDraft.Should().NotBeSameAs(victimDraft);
            otherDraft.StudentId.Should().Be(_student2.Id);
            victimDraft.Answers.Should().BeEquivalentTo(new Dictionary<int, string> { [0] = "B" });
            victim.GetOrStartDraft(quiz.Id, quiz.Questions.Count).Should().BeSameAs(victimDraft); // not cleared
        }
        finally { victim.ClearDraft(quiz.Id); other.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void Drafts_CannotBeStartedSavedOrClearedByNonStudents()
    {
        var quiz = ActiveQuiz(id: 42);
        var victim = StudentReadyFor(quiz);
        var victimDraft = victim.GetOrStartDraft(quiz.Id, quiz.Questions.Count);
        var admin = LoggedIn("admin");
        try
        {
            admin.SaveDraft(quiz.Id, AllCorrect).Should().BeFalse();
            admin.GetOrStartDraft(quiz.Id, quiz.Questions.Count).Should().NotBeSameAs(victimDraft);
            admin.ClearDraft(quiz.Id);
            CreateState().SaveDraft(quiz.Id, AllCorrect).Should().BeFalse(); // logged out

            victimDraft.Answers.Should().BeEmpty();
            victim.GetOrStartDraft(quiz.Id, quiz.Questions.Count).Should().BeSameAs(victimDraft);
        }
        finally { victim.ClearDraft(quiz.Id); }
    }

    [Fact]
    public void SubmitAttempt_ByAnEnrolledClassmateForTheVictim_IsRejected()
    {
        var quiz = ActiveQuiz(id: 43);
        StudentReadyFor(quiz);
        _enrollmentTable.Add(new StudentCourse { StudentId = _student2.Id, CourseId = quiz.CourseId });
        var other = LoggedIn("student2");

        other.SubmitAttempt(new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id, Answers = new(AllCorrect) }).Should().BeFalse();
        _attempts.Verify(r => r.Add(It.IsAny<QuizAttempt>()), Times.Never);
    }

    [Fact]
    public void AddQuiz_RecordsTheLoggedInUserAsAuthor_NotTheSubmittedId()
    {
        var quiz = ActiveQuiz(id: 44);
        quiz.CreatedById = 99;   // forged author

        LoggedIn("admin").AddQuiz(quiz).Should().BeTrue();

        _quizzes.Verify(r => r.Add(It.Is<Quiz>(q => q.CreatedById == _admin.Id)), Times.Once);
    }

    // ── Per-client login limit (password spraying across usernames) ──

    [Fact]
    public void Login_AfterTooManyFailuresFromOneClient_IsRefusedForEveryUsername()
    {
        Spray("10.0.0.1", ClientMaxFailures);

        var state = FromClient("10.0.0.1");
        state.Login("student", "123").Should().BeFalse();   // right password, still blocked
        state.ClientLockoutRemaining().Should().NotBeNull();
        state.LoginLockoutRemaining("student").Should().BeNull();   // no single username was locked
        _hasher.Verify(h => h.Verify("123", It.IsAny<string>()), Times.Never);   // no BCrypt work while blocked
    }

    [Fact]
    public void ClientLimit_DoesNotAffectOtherClients_AndExpires()
    {
        Spray("10.0.0.2", ClientMaxFailures);

        FromClient("10.0.0.3").Login("student", "123").Should().BeTrue();
        _clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        FromClient("10.0.0.2").Login("student", "123").Should().BeTrue();
    }

    [Fact]
    public void ClientLimit_BelowTheThreshold_AllowsLogin()
    {
        Spray("10.0.0.4", ClientMaxFailures - 1);

        var state = FromClient("10.0.0.4");
        state.ClientLockoutRemaining().Should().BeNull();
        state.Login("student", "123").Should().BeTrue();
    }

    [Fact]
    public void ClientLimit_WithoutAClientKey_IsNotApplied()
    {
        for (int i = 0; i < ClientMaxFailures + 2; i++) CreateState().Login($"user{i}", "wrong").Should().BeFalse();

        CreateState().Login("student", "123").Should().BeTrue();
    }

    // ── Answer review: correct answers only after the quiz closes ──

    private AppState StudentWithAttempt(Quiz quiz)
    {
        var state = StudentReadyFor(quiz);
        _attempts.Setup(r => r.Get(quiz.Id, _student.Id)).Returns(new QuizAttempt
        {
            QuizId = quiz.Id, StudentId = _student.Id, Answers = new() { [0] = "A", [1] = "B" }
        });
        return state;
    }

    [Fact]
    public void GetAnswerReview_WhileTheQuizIsOpen_IsHidden()
    {
        var quiz = ActiveQuiz(id: 45);

        StudentWithAttempt(quiz).GetAnswerReview(quiz.Id).Should().BeNull();
    }

    [Fact]
    public void GetAnswerReview_DuringTheLateSubmitGrace_IsHidden()
    {
        var quiz = ActiveQuiz(id: 46);
        quiz.EndDate = DateTime.Now.AddSeconds(-30);   // closed, but late auto-submits are still accepted

        StudentWithAttempt(quiz).GetAnswerReview(quiz.Id).Should().BeNull();
    }

    [Fact]
    public void GetAnswerReview_AfterTheQuizCloses_ShowsCorrectAndChosenAnswers()
    {
        var quiz = ActiveQuiz(id: 47);
        quiz.StartDate = DateTime.Now.AddHours(-3);
        quiz.EndDate = DateTime.Now.AddHours(-1);

        var review = StudentWithAttempt(quiz).GetAnswerReview(quiz.Id);

        review.Should().HaveCount(4);
        review!.Select(r => r.CorrectAnswer).Should().AllBe("A");
        review.Select(r => r.MyAnswer).Should().Equal("A", "B", null, null);
    }

    [Fact]
    public void GetAnswerReview_WithoutAnAttemptOrForNonStudents_IsHidden()
    {
        var quiz = ActiveQuiz(id: 48);
        quiz.StartDate = DateTime.Now.AddHours(-3);
        quiz.EndDate = DateTime.Now.AddHours(-1);
        _quizzes.Setup(r => r.GetById(quiz.Id)).Returns(quiz);

        LoggedIn("student").GetAnswerReview(quiz.Id).Should().BeNull();   // no attempt
        LoggedIn("admin").GetAnswerReview(quiz.Id).Should().BeNull();
        CreateState().GetAnswerReview(quiz.Id).Should().BeNull();         // logged out
    }

    // ── Localized messages (Resources/AppStateMessages*.resx, picked by the UI culture) ──

    private string? CaptureToast(AppState state, Action act)
    {
        string? toast = null;
        state.OnNotify += n => toast = n.Message;
        act();
        return toast;
    }

    [Theory]
    // The name is wrapped in bidi isolates (FSI…PDI) so it keeps its order inside the sentence.
    [InlineData("ar-JO", "أهلاً ⁨مدير⁩!")]
    [InlineData("en", "Welcome, ⁨مدير⁩!")]
    public void Login_WelcomeToast_FollowsTheUiLanguage(string culture, string expected)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var state = CreateState();

        CaptureToast(state, () => state.Login("admin", "123")).Should().Be(expected);
    }

    [Theory]
    [InlineData("ar-JO", "كلمة المرور 8 أحرف على الأقل")]
    [InlineData("en", "The password must be at least 8 characters")]
    public void AddUser_PasswordPolicyMessage_FollowsTheUiLanguage(string culture, string expected)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var state = LoggedIn("admin");

        CaptureToast(state, () => state.AddUser(NewUser("12345"))).Should().Be(expected);
    }

    [Theory]
    [InlineData("ar-JO", "إضافة المواد للمدير فقط")]
    [InlineData("en", "Only the admin can add courses")]
    public void PermissionMessage_FollowsTheUiLanguage(string culture, string expected)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var state = LoggedIn("student");

        CaptureToast(state, () => state.AddCourse(new CourseModel { Title = "مادة", Code = "X3", TeacherId = _teacher.Id }))
            .Should().Be(expected);
    }

    [Theory]
    [InlineData("ar-JO", "أدخل عنوان الاختبار", "السؤال 2: الخيارات مكررة")]
    [InlineData("en", "Enter the quiz title", "Question 2: the options are duplicated")]
    public void ValidateQuiz_Messages_FollowTheUiLanguage(string culture, string noTitle, string duplicateOptions)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var quiz = ActiveQuiz();
        quiz.Questions[1].Options = new() { "A", "A" };

        AppState.ValidateQuiz(quiz).Should().Be(duplicateOptions);
        quiz.Title = " ";
        AppState.ValidateQuiz(quiz).Should().Be(noTitle);
    }

    [Theory]
    [InlineData("ar-JO", "لم يبدأ الاختبار بعد")]
    [InlineData("en", "The quiz has not started yet")]
    public void SubmitAttempt_BeforeTheQuizOpens_SaysItHasNotStarted(string culture, string expected)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var quiz = ActiveQuiz(id: 37);
        quiz.StartDate = DateTime.Now.AddHours(1);
        quiz.EndDate = DateTime.Now.AddHours(2);
        var state = StudentReadyFor(quiz);

        CaptureToast(state, () => state.SubmitAttempt(new QuizAttempt { QuizId = quiz.Id, StudentId = _student.Id }).Should().BeFalse())
            .Should().Be(expected);
        _attempts.Verify(r => r.Add(It.IsAny<QuizAttempt>()), Times.Never);
    }

    [Fact]
    public void Messages_UseArabicForAnyNonEnglishCulture()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
        var state = LoggedIn("admin");

        CaptureToast(state, () => state.DeleteUser(_admin.Id)).Should().Be("لا يمكنك حذف حسابك الحالي");
    }
}
