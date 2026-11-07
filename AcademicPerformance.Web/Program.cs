using Microsoft.EntityFrameworkCore;
using AcademicPerformance.Infrastructure.Persistence;
using AcademicPerformance.Infrastructure.Repositories;
using AcademicPerformance.Infrastructure.Security;
using AcademicPerformance.Infrastructure.Services;
using AcademicPerformance.Domain.Enums;
using AcademicPerformance.Domain.Interfaces;
using AcademicPerformance.Application.Services;
using AcademicPerformance.Web.Components;
using AcademicPerformance.Web.Services;
using MudBlazor.Services;
using Microsoft.AspNetCore.Localization;
using System.Globalization;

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
// Its language follows the request culture (from the culture cookie) until every page is moved to .resx.
builder.Services.AddScoped(sp =>
{
    var state = ActivatorUtilities.CreateInstance<AppState>(sp);
    state.SetLanguage(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? AppLanguage.Arabic : AppLanguage.English);
    return state;
});
builder.Services.AddScoped<UserSession>();

// ── MudBlazor ──
builder.Services.AddMudServices();

// ── Localization: .resx files under Resources/, culture chosen by cookie only (Arabic unless the user switched) ──
builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Security headers on every response. Placed after the exception handler so re-executed error pages get them too.
// CSP is limited to frame-ancestors: the PDF viewer frames /files/{id} from this site, and a fuller policy
// would risk breaking Blazor/MudBlazor scripts and styles.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers["Content-Security-Policy"] = "frame-ancestors 'self'";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next();
});
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseRequestLocalization(new RequestLocalizationOptions
{
    // Only the UI culture (texts, direction) changes with the language; number/date formatting stays fixed.
    DefaultRequestCulture = new RequestCulture(AppCultures.Formatting, AppCultures.Supported[0]),
    SupportedCultures = [AppCultures.Formatting],
    SupportedUICultures = AppCultures.Supported,
    // No Accept-Language provider: Arabic stays the default whatever the browser language is.
    RequestCultureProviders = [new CookieRequestCultureProvider()]
});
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
// Saves the chosen language in the culture cookie, then reloads the page it came from (local URLs only).
app.MapGet("/culture/set", (string? culture, string? redirectUri, HttpContext context) =>
{
    if (AppCultures.IsSupported(culture))
        context.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(AppCultures.Formatting.Name, culture!)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });
    bool local = redirectUri is ['/', ..] && !redirectUri.StartsWith("//") && !redirectUri.StartsWith("/\\");
    return Results.LocalRedirect(local ? redirectUri! : "/");
});
app.MapRazorComponents<App>()
    // frame-ancestors is already sent on every response by the security-headers middleware above;
    // Blazor's own copy would duplicate the header on pages.
    .AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null);

app.Run();