using Microsoft.EntityFrameworkCore;
using AcademicPerformance.Infrastructure.Persistence;
using AcademicPerformance.Infrastructure.Repositories;
using AcademicPerformance.Infrastructure.Security;
using AcademicPerformance.Infrastructure.Services;
using AcademicPerformance.Domain.Interfaces;
using AcademicPerformance.Application.Services;
using AcademicPerformance.Web.Components;
using AcademicPerformance.Web.Services;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ── Database ──
builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
        // Retries transient failures (dropped connections, LocalDB waking up) up to 3 times.
        sql => sql.EnableRetryOnFailure(maxRetryCount: 3)));

// ── Repositories ──
builder.Services.AddSingleton<IUserRepository, UserRepository>();
builder.Services.AddSingleton<ICourseRepository, CourseRepository>();
builder.Services.AddSingleton<IFileRepository, FileRepository>();
builder.Services.AddSingleton<IEnrollmentRepository, EnrollmentRepository>();
builder.Services.AddSingleton<IQuizRepository, QuizRepository>();
builder.Services.AddSingleton<IAttemptRepository, AttemptRepository>();
builder.Services.AddSingleton<IAnnouncementRepository, AnnouncementRepository>();
builder.Services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
builder.Services.AddSingleton<ISectionRepository, SectionRepository>();
builder.Services.AddSingleton<IDocumentTextExtractor, DocumentTextExtractor>();
// Failed-login counters must be shared by all circuits, or a new tab would reset them.
builder.Services.AddSingleton<LoginThrottle>();

// ── AI assistant (OpenRouter) and file delivery ──
// AI requests per user, shared by all of that user's tabs (cost control).
var aiLimit = builder.Configuration.GetSection("AiRateLimit");
builder.Services.AddSingleton<IAiRateLimiter>(new AiRateLimiter(
    aiLimit.GetValue("MaxRequests", 20), TimeSpan.FromMinutes(aiLimit.GetValue("WindowMinutes", 10.0))));
builder.Services.AddHttpClient<AIService>(c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton<FileAccessTokens>();

// ── AppState: one per circuit, so every user has their own session ──
builder.Services.AddScoped<AppState>();
builder.Services.AddScoped<UserSession>();

// ── MudBlazor ──
builder.Services.AddMudServices();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();
app.MapStaticAssets();

// Serves an uploaded file to the browser (PDF iframe / download) when a valid token from FileAccessTokens is supplied.
app.MapGet("/files/{id:int}", (int id, string? t, bool? download, FileAccessTokens tokens, IFileRepository files) =>
{
    if (!tokens.Validate(t, id)) return Results.NotFound();
    var f = files.GetById(id);
    if (f?.FileData == null) return Results.NotFound();
    return download == true
        ? Results.File(f.FileData, f.ContentType, f.Name)
        : Results.File(f.FileData, f.ContentType);
});
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();