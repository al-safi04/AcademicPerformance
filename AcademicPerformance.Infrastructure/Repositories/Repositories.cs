using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AcademicPerformance.Domain.Entities;
using AcademicPerformance.Domain.Interfaces;
using AcademicPerformance.Infrastructure.Persistence;

namespace AcademicPerformance.Infrastructure.Repositories;

/// <summary>
/// Shared plumbing: a short-lived context per call. Reads are untracked and, on failure, are logged and
/// return the fallback (empty list / null) so a page can still render. Writes are NOT swallowed — the
/// exception reaches AppState, which reports it to the user instead of pretending the save worked.
/// </summary>
public abstract class RepositoryBase
{
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly ILogger _log;

    protected RepositoryBase(IDbContextFactory<AppDbContext> factory, ILogger log)
    {
        _factory = factory;
        _log = log;
    }

    protected T Read<T>(Func<AppDbContext, T> query, T fallback, [CallerMemberName] string operation = "")
    {
        try
        {
            using var db = _factory.CreateDbContext();
            return query(db);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Read {Repository}.{Operation} failed; returning fallback", GetType().Name, operation);
            return fallback;
        }
    }

    protected void Write(Action<AppDbContext> change)
    {
        using var db = _factory.CreateDbContext();
        change(db);
        db.SaveChanges();
    }
}

public class UserRepository : RepositoryBase, IUserRepository
{
    public UserRepository(IDbContextFactory<AppDbContext> f, ILogger<UserRepository> log) : base(f, log) { }

    public List<AppUser> GetAll() => Read(db => db.Users.AsNoTracking().ToList(), new List<AppUser>());

    public AppUser? GetById(int id) => Read(db => db.Users.AsNoTracking().FirstOrDefault(u => u.Id == id), null);

    public AppUser? GetByUsername(string username) =>
        Read(db => db.Users.AsNoTracking().FirstOrDefault(u => u.Username == username), null);

    // Username is a unique column with a case-insensitive SQL Server collation, so plain equality is enough and index-friendly.
    public bool UsernameExists(string username) => Read(db => db.Users.AsNoTracking().Any(u => u.Username == username), false);

    public void Add(AppUser user) => Write(db => db.Users.Add(user));

    public void Update(AppUser user) => Write(db => db.Users.Update(user));

    public void Delete(int id) => Write(db =>
    {
        var u = db.Users.Find(id);
        if (u == null) return;
        db.Enrollments.RemoveRange(db.Enrollments.Where(e => e.StudentId == id));
        db.StudentSections.RemoveRange(db.StudentSections.Where(s => s.StudentId == id));
        db.Users.Remove(u);
    });
}

public class CourseRepository : RepositoryBase, ICourseRepository
{
    public CourseRepository(IDbContextFactory<AppDbContext> f, ILogger<CourseRepository> log) : base(f, log) { }

    public List<CourseModel> GetAll() => Read(db => db.Courses.AsNoTracking().ToList(), new List<CourseModel>());

    public CourseModel? GetById(int id) => Read(db => db.Courses.AsNoTracking().FirstOrDefault(c => c.Id == id), null);

    public List<CourseModel> GetForTeacher(int teacherId) =>
        Read(db => db.Courses.AsNoTracking().Where(c => c.TeacherId == teacherId).ToList(), new List<CourseModel>());

    public void Add(CourseModel course) => Write(db => db.Courses.Add(course));
}

public class FileRepository : RepositoryBase, IFileRepository
{
    public FileRepository(IDbContextFactory<AppDbContext> f, ILogger<FileRepository> log) : base(f, log) { }

    // Projection skips FileData so listing a course never pulls the uploaded blobs.
    public List<CourseFile> GetForCourse(int courseId) => Read(db => db.Files.AsNoTracking()
        .Where(f => f.CourseId == courseId).OrderByDescending(f => f.UploadedAt)
        .Select(f => new CourseFile
        {
            Id = f.Id, CourseId = f.CourseId, Name = f.Name, Description = f.Description, Content = f.Content,
            Type = f.Type, UploadedBy = f.UploadedBy, UploadedAt = f.UploadedAt,
            ContentType = f.ContentType, FileSize = f.FileSize
        }).ToList(), new List<CourseFile>());

    public CourseFile? GetById(int fileId) => Read(db => db.Files.AsNoTracking().FirstOrDefault(f => f.Id == fileId), null);

    public Dictionary<int, int> CountByCourse() => Read(db => db.Files.AsNoTracking()
        .GroupBy(f => f.CourseId).Select(g => new { g.Key, Count = g.Count() })
        .ToDictionary(x => x.Key, x => x.Count), new Dictionary<int, int>());

    public void Add(CourseFile file) => Write(db => db.Files.Add(file));

    public void Delete(int fileId) => Write(db =>
    {
        // Delete by key without loading the (possibly 10 MB) blob.
        var stub = new CourseFile { Id = fileId };
        if (!db.Files.Any(f => f.Id == fileId)) return;
        db.Files.Attach(stub);
        db.Files.Remove(stub);
    });
}

public class EnrollmentRepository : RepositoryBase, IEnrollmentRepository
{
    public EnrollmentRepository(IDbContextFactory<AppDbContext> f, ILogger<EnrollmentRepository> log) : base(f, log) { }

    public List<StudentCourse> GetAll() => Read(db => db.Enrollments.AsNoTracking().ToList(), new List<StudentCourse>());

    public List<StudentCourse> GetForStudent(int studentId) =>
        Read(db => db.Enrollments.AsNoTracking().Where(e => e.StudentId == studentId).ToList(), new List<StudentCourse>());

    public List<StudentCourse> GetForCourse(int courseId) =>
        Read(db => db.Enrollments.AsNoTracking().Where(e => e.CourseId == courseId).ToList(), new List<StudentCourse>());

    public bool Exists(int studentId, int courseId) =>
        Read(db => db.Enrollments.AsNoTracking().Any(e => e.StudentId == studentId && e.CourseId == courseId), false);

    public void Add(StudentCourse enrollment) => Write(db => db.Enrollments.Add(enrollment));

    public void Remove(int studentId, int courseId) => Write(db =>
    {
        var e = db.Enrollments.FirstOrDefault(x => x.StudentId == studentId && x.CourseId == courseId);
        if (e != null) db.Enrollments.Remove(e);
    });
}

public class QuizRepository : RepositoryBase, IQuizRepository
{
    public QuizRepository(IDbContextFactory<AppDbContext> f, ILogger<QuizRepository> log) : base(f, log) { }

    public List<Quiz> GetAll() => Read(db => db.Quizzes.AsNoTracking().ToList(), new List<Quiz>());

    public List<Quiz> GetForCourse(int courseId) => Read(db => db.Quizzes.AsNoTracking()
        .Where(q => q.CourseId == courseId).OrderByDescending(q => q.StartDate).ToList(), new List<Quiz>());

    public Quiz? GetById(int quizId) => Read(db => db.Quizzes.AsNoTracking().FirstOrDefault(q => q.Id == quizId), null);

    public void Add(Quiz quiz) => Write(db => db.Quizzes.Add(quiz));

    public void Delete(int quizId) => Write(db =>
    {
        var q = db.Quizzes.Find(quizId);
        if (q == null) return;
        db.Attempts.RemoveRange(db.Attempts.Where(a => a.QuizId == quizId));
        db.Quizzes.Remove(q);
    });

    public void Update(Quiz quiz) => Write(db => db.Quizzes.Update(quiz));
}

public class AttemptRepository : RepositoryBase, IAttemptRepository
{
    public AttemptRepository(IDbContextFactory<AppDbContext> f, ILogger<AttemptRepository> log) : base(f, log) { }

    public List<QuizAttempt> GetForQuiz(int quizId) =>
        Read(db => db.Attempts.AsNoTracking().Where(a => a.QuizId == quizId).ToList(), new List<QuizAttempt>());

    public List<QuizAttempt> GetForQuizzes(IEnumerable<int> quizIds)
    {
        var ids = quizIds.Distinct().ToList();
        if (ids.Count == 0) return new();
        return Read(db => db.Attempts.AsNoTracking().Where(a => ids.Contains(a.QuizId)).ToList(), new List<QuizAttempt>());
    }

    public List<QuizAttempt> GetForStudent(int studentId) =>
        Read(db => db.Attempts.AsNoTracking().Where(a => a.StudentId == studentId).ToList(), new List<QuizAttempt>());

    public Dictionary<int, double> AverageScoreByCourse() => Read(db => db.Attempts.AsNoTracking()
        .Where(a => a.TotalQuestions > 0)
        .Join(db.Quizzes, a => a.QuizId, q => q.Id, (a, q) => new { q.CourseId, Pct = a.Score * 100.0 / a.TotalQuestions })
        .GroupBy(x => x.CourseId)
        .Select(g => new { g.Key, Avg = g.Average(x => x.Pct) })
        .ToDictionary(x => x.Key, x => Math.Round(x.Avg, 1)), new Dictionary<int, double>());

    public QuizAttempt? Get(int quizId, int studentId) =>
        Read(db => db.Attempts.AsNoTracking().FirstOrDefault(a => a.QuizId == quizId && a.StudentId == studentId), null);

    public bool HasAttempted(int quizId, int studentId) =>
        Read(db => db.Attempts.AsNoTracking().Any(a => a.QuizId == quizId && a.StudentId == studentId), false);

    public void Add(QuizAttempt attempt) => Write(db => db.Attempts.Add(attempt));

    public void DeleteForQuiz(int quizId) => Write(db => db.Attempts.RemoveRange(db.Attempts.Where(a => a.QuizId == quizId)));
}

public class AnnouncementRepository : RepositoryBase, IAnnouncementRepository
{
    public AnnouncementRepository(IDbContextFactory<AppDbContext> f, ILogger<AnnouncementRepository> log) : base(f, log) { }

    public List<Announcement> GetForCourses(IEnumerable<int> courseIds)
    {
        var ids = courseIds.ToList();
        return Read(db => db.Announcements.AsNoTracking().Where(a => ids.Contains(a.CourseId))
            .OrderByDescending(a => a.IsImportant).ThenByDescending(a => a.CreatedAt).ToList(), new List<Announcement>());
    }

    public Announcement? GetById(int id) => Read(db => db.Announcements.AsNoTracking().FirstOrDefault(a => a.Id == id), null);

    public void Add(Announcement announcement) => Write(db => db.Announcements.Add(announcement));

    public void Delete(int id) => Write(db =>
    {
        var a = db.Announcements.Find(id);
        if (a != null) db.Announcements.Remove(a);
    });
}

public class SectionRepository : RepositoryBase, ISectionRepository
{
    public SectionRepository(IDbContextFactory<AppDbContext> f, ILogger<SectionRepository> log) : base(f, log) { }

    public List<Section> GetAll() => Read(db => db.Sections.AsNoTracking()
        .OrderBy(s => s.CourseId).ThenBy(s => s.SectionNumber).ToList(), new List<Section>());

    public List<Section> GetForCourse(int courseId) => Read(db => db.Sections.AsNoTracking()
        .Where(s => s.CourseId == courseId).OrderBy(s => s.SectionNumber).ToList(), new List<Section>());

    public Section? GetById(int id) => Read(db => db.Sections.AsNoTracking().FirstOrDefault(s => s.Id == id), null);

    public void Add(Section section) => Write(db => db.Sections.Add(section));

    public void Delete(int id) => Write(db =>
    {
        var s = db.Sections.Find(id);
        if (s == null) return;
        db.StudentSections.RemoveRange(db.StudentSections.Where(ss => ss.SectionId == id));
        db.Sections.Remove(s);
    });

    public List<StudentSection> GetMembershipsForCourse(int courseId) => Read(db => db.StudentSections.AsNoTracking()
        .Where(ss => db.Sections.Any(s => s.Id == ss.SectionId && s.CourseId == courseId)).ToList(), new List<StudentSection>());

    public List<StudentSection> GetAllMemberships() =>
        Read(db => db.StudentSections.AsNoTracking().ToList(), new List<StudentSection>());

    public void EnrollStudent(int studentId, int sectionId) => Write(db =>
    {
        var section = db.Sections.AsNoTracking().FirstOrDefault(s => s.Id == sectionId);
        if (section == null) return;
        // A student belongs to at most one section per course.
        var sameCourse = db.Sections.Where(s => s.CourseId == section.CourseId).Select(s => s.Id);
        db.StudentSections.RemoveRange(db.StudentSections.Where(ss => ss.StudentId == studentId && sameCourse.Contains(ss.SectionId)));
        db.StudentSections.Add(new StudentSection { StudentId = studentId, SectionId = sectionId, EnrolledAt = DateTime.Now });
    });
}
