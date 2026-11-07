using AcademicPerformance.Domain.Entities;

namespace AcademicPerformance.Domain.Interfaces;

public interface IUserRepository
{
    List<AppUser> GetAll();
    AppUser? GetById(int id);
    AppUser? GetByUsername(string username);
    bool UsernameExists(string username);
    void Add(AppUser user);
    void Update(AppUser user);
    void Delete(int id);
}

public interface ICourseRepository
{
    List<CourseModel> GetAll();
    CourseModel? GetById(int id);
    List<CourseModel> GetForTeacher(int teacherId);
    void Add(CourseModel course);
}

public interface IFileRepository
{
    /// <summary>Files of a course without their binary data.</summary>
    List<CourseFile> GetForCourse(int courseId);
    /// <summary>One file including its binary data.</summary>
    CourseFile? GetById(int fileId);
    /// <summary>courseId → number of files, in one query.</summary>
    Dictionary<int, int> CountByCourse();
    void Add(CourseFile file);
    void Delete(int fileId);
}

public interface IEnrollmentRepository
{
    List<StudentCourse> GetAll();
    List<StudentCourse> GetForStudent(int studentId);
    List<StudentCourse> GetForCourse(int courseId);
    bool Exists(int studentId, int courseId);
    void Add(StudentCourse enrollment);
    void Remove(int studentId, int courseId);
}

public interface IQuizRepository
{
    List<Quiz> GetAll();
    List<Quiz> GetForCourse(int courseId);
    Quiz? GetById(int quizId);
    void Add(Quiz quiz);
    void Delete(int quizId);
    void Update(Quiz quiz);
}

public interface IAttemptRepository
{
    List<QuizAttempt> GetForQuiz(int quizId);
    /// <summary>All attempts of several quizzes in one query (avoids a query per quiz).</summary>
    List<QuizAttempt> GetForQuizzes(IEnumerable<int> quizIds);
    List<QuizAttempt> GetForStudent(int studentId);
    /// <summary>courseId → average attempt percentage, computed in SQL.</summary>
    Dictionary<int, double> AverageScoreByCourse();
    QuizAttempt? Get(int quizId, int studentId);
    bool HasAttempted(int quizId, int studentId);
    void Add(QuizAttempt attempt);
    void DeleteForQuiz(int quizId);
}

public interface IAnnouncementRepository
{
    List<Announcement> GetForCourses(IEnumerable<int> courseIds);
    Announcement? GetById(int id);
    void Add(Announcement announcement);
    void Delete(int id);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
    /// <summary>A valid hash of a random secret. Verifying against it costs as much as a real check,
    /// so a login for an unknown username takes the same time as one with a wrong password.</summary>
    string DummyHash { get; }
}

public interface ISectionRepository
{
    List<Section> GetAll();
    List<Section> GetForCourse(int courseId);
    Section? GetById(int id);
    void Add(Section section);
    void Delete(int id);
    List<StudentSection> GetMembershipsForCourse(int courseId);
    List<StudentSection> GetAllMemberships();
    /// <summary>Puts the student in this section, removing them from any other section of the same course.</summary>
    void EnrollStudent(int studentId, int sectionId);
}

public interface IAiRateLimiter
{
    /// <summary>Counts one AI request for the user. False (with the wait time) when the user is over the limit.</summary>
    bool TryAcquire(string userKey, out TimeSpan retryAfter);
}

public interface IDocumentTextExtractor
{
    /// <summary>Plain text of a .docx / .pptx file (paragraphs separated by blank lines), or "" when not supported.</summary>
    string Extract(string fileName, byte[] data);
}
