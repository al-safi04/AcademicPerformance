using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using AcademicPerformance.Domain.Entities;
using System.Text.Json;

namespace AcademicPerformance.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<AppUser> Users { get; set; }
    public DbSet<CourseModel> Courses { get; set; }
    public DbSet<CourseFile> Files { get; set; }
    public DbSet<StudentCourse> Enrollments { get; set; }
    public DbSet<Quiz> Quizzes { get; set; }
    public DbSet<QuizAttempt> Attempts { get; set; }
    public DbSet<Announcement> Announcements { get; set; }
    public DbSet<Section> Sections { get; set; }
    public DbSet<StudentSection> StudentSections { get; set; }

    // BCrypt hash of the demo password "123". Precomputed: a fresh salt per build would change the model every time.
    private const string DemoPasswordHash = "$2a$11$HnZiY53jQw9aNikY3cKNv.w7sHRIwKhLDTJoCQbVZXM4/WwDekuam";

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<StudentCourse>()
            .HasKey(sc => new { sc.StudentId, sc.CourseId });

        b.Entity<QuizAttempt>()
            .HasIndex(a => new { a.QuizId, a.StudentId })
            .IsUnique();

        b.Entity<Quiz>()
            .Property(q => q.Questions)
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<QuizQuestion>>(v, (JsonSerializerOptions?)null) ?? new(),
                JsonComparer<List<QuizQuestion>>()
            );

        b.Entity<QuizAttempt>()
            .Property(a => a.Answers)
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<Dictionary<int, string>>(v, (JsonSerializerOptions?)null) ?? new(),
                JsonComparer<Dictionary<int, string>>()
            );

        b.Entity<Announcement>()
            .HasIndex(a => a.CourseId);

        b.Entity<Section>()
            .HasIndex(s => new { s.CourseId, s.SectionNumber, s.AcademicYear })
            .IsUnique();
        b.Entity<Section>().Property(s => s.AcademicYear).HasMaxLength(20);

        b.Entity<StudentSection>()
            .HasKey(ss => new { ss.StudentId, ss.SectionId });

        // ── Indexes for the hot lookups. Single-column indexes that would duplicate the leading column of an
        // existing key/index are intentionally omitted: QuizAttempt.QuizId is covered by (QuizId, StudentId),
        // StudentCourse.StudentId by the (StudentId, CourseId) primary key, Quiz.CourseId by (CourseId, StartDate, EndDate).
        b.Entity<AppUser>().Property(u => u.Username).HasMaxLength(100);
        b.Entity<AppUser>().HasIndex(u => u.Username).IsUnique();
        b.Entity<QuizAttempt>().HasIndex(a => a.StudentId);
        b.Entity<CourseFile>().HasIndex(f => f.CourseId);
        b.Entity<StudentCourse>().HasIndex(e => e.CourseId);
        b.Entity<Quiz>().HasIndex(q => new { q.CourseId, q.StartDate, q.EndDate });
        b.Entity<StudentSection>().HasIndex(ss => ss.SectionId);

        // Demo data (users, courses, enrollments, files, quizzes, attempts) lives in SeedData.cs.
        SeedData.Apply(b, DemoPasswordHash);
    }

    /// <summary>Compares JSON-stored collections by content so in-place edits are detected.</summary>
    private static ValueComparer<T> JsonComparer<T>() where T : class, new() => new(
        (a, c) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(c, (JsonSerializerOptions?)null),
        v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null).GetHashCode(),
        v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null) ?? new T());
}