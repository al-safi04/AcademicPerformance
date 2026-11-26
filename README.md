# Academic Performance Platform

A university learning management system with built-in learning analytics and an AI study assistant, built with Blazor Server and Clean Architecture.

<p dir="rtl">منصة جامعية لإدارة التعلّم وتحليل الأداء الأكاديمي، بواجهة عربية أولاً ومساعد دراسي بالذكاء الاصطناعي.</p>

[![CI](https://github.com/al-safi04/AcademicPerformance/actions/workflows/ci.yml/badge.svg)](https://github.com/al-safi04/AcademicPerformance/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue)](LICENSE)

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/home.png" alt="Course list"><br><sub>Course list (student)</sub></td>
    <td width="50%"><img src="docs/screenshots/course-viewer.png" alt="Course viewer and AI assistant"><br><sub>Course viewer and AI assistant</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/student-dashboard.png" alt="Student dashboard"><br><sub>Student dashboard</sub></td>
    <td><img src="docs/screenshots/take-quiz.png" alt="Timed quiz"><br><sub>Timed quiz</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/teacher-course.png" alt="Teacher course management"><br><sub>Teacher course management</sub></td>
    <td><img src="docs/screenshots/ai-analytics.png" alt="Learning analytics"><br><sub>Learning analytics</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/admin-panel.png" alt="Admin panel"><br><sub>Admin panel</sub></td>
    <td><img src="docs/screenshots/login.png" alt="Login"><br><sub>Login</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/dark-mode.png" alt="Dark mode"><br><sub>Dark mode</sub></td>
    <td align="center"><img src="docs/screenshots/course-mobile.png" alt="Course page on a phone" width="45%"><br><sub>Course page on a phone</sub></td>
  </tr>
</table>

## Features

### Students
- Course list and a personal dashboard with active and upcoming quizzes and a score-over-time chart.
- In-browser viewer for course files: PDF, Word (.docx) and PowerPoint (.pptx).
- Timed quizzes with a waiting room, countdown, server-side deadline and auto-submit. Answers are saved as drafts while the quiz is open.
- Quiz history. Correct answers are shown only after the quiz closes.
- Course announcements, with important items highlighted.

### Teachers
- Upload course material; text is extracted from PDF, DOCX and PPTX for viewing and for the AI assistant. Uploads are validated by type, size and real file content.
- Quiz builder with start and end dates, duration and question editing.
- Per-quiz results, student roster by section, grade distribution and question difficulty.
- Course announcements.
- Learning analytics report for each course (see below).

### Administrators
- User management for students, teachers and admins.
- Course management with a summary of students, files, quizzes and average score per course.
- Sections, and an enrollment matrix for assigning students to courses.

## AI assistant

The assistant works on the file the student has open:

- **Summary** of the file.
- **Explain** the whole file or a specific topic in it.
- **Practice quiz** generated from the file, with selectable difficulty and question count (larger quizzes are generated in parallel batches).
- **Chat with the file** (retrieval-augmented): the file is split into passages, the passages that best match the question are retrieved by keyword overlap on normalized Arabic/English text, and only those are sent to the model with the conversation history.

Summaries, explanations and chat answers follow the UI language; practice quizzes follow the document's language. Answers are rendered as Markdown with raw HTML disabled and the output sanitized.

**Model.** Requests go through [OpenRouter](https://openrouter.ai), so any model it offers can be used. The model is set in `OpenRouter:Model` in `appsettings.json` (default: `google/gemma-4-31b-it:free`, a free model that handles Arabic well). Free models have daily limits and shared capacity that the provider may rate-limit; any paid model id works as well.

**Local fallback mode.** Without an API key the app still runs: the assistant uses built-in local generators (extractive summary, keyword-based explanation, simple practice questions) and says "local mode" in the panel. If a key is set but a request fails (no credit, provider rate limit, timeout), the panel says the AI service is unavailable and shows the local result instead.

**Limits.** Each user is limited to 20 AI requests per 10 minutes (`AiRateLimit` in `appsettings.json`). Leaving the page cancels a pending request.

**Privacy.** When AI features are used, the content of the selected file and the student's questions are sent to OpenRouter and the configured model provider. Without an API key, nothing is sent.

## Learning analytics

The analytics engine is plain C# with no ML libraries, and its output is deterministic:

- **K-Means clustering** groups students by performance profile (KMeans++ initialization, k chosen by silhouette score).
- **Collaborative filtering** finds students with similar mistakes and forms weak-topic study groups.
- **Holt linear trend forecasting** predicts each student's next score, back-tested against real results.
- **Anomaly detection** flags sudden drops or spikes, very fast submissions, near-identical answer sets and low participation, with a severity level.
- **Rasch 1PL model** estimates student ability and question difficulty on the same scale.
- **Topic mastery** measures how well the class understands each topic.
- **Report generator** writes a readable report (Arabic or English) with a class health index and recommendations.

## Tech stack and architecture

- .NET 10, C# 14, ASP.NET Core, Blazor Server (interactive server rendering)
- MudBlazor and custom CSS
- Entity Framework Core 10 on SQL Server (LocalDB for development)
- OpenRouter for AI; Markdig and HtmlSanitizer for rendering AI answers
- BCrypt for password hashing
- xUnit, Moq and FluentAssertions for tests

The solution follows Clean Architecture; dependencies point inward:

```
AcademicPerformance.Web             Blazor UI, DI composition root, file endpoint, per-circuit session
        |
        +--> AcademicPerformance.Application      use cases (AppState), analytics engine, DTOs
        |            |
        +--> AcademicPerformance.Infrastructure   EF Core, repositories, migrations, seed data,
        |            |                            BCrypt, OpenRouter client, text extraction
        |            v
        +--> AcademicPerformance.Domain           entities, enums, repository/service interfaces
                                                  (no external dependencies)

AcademicPerformance.Tests           unit tests (Application layer, AI prompts, localization, Markdown)
```

Repositories are singletons that create a short-lived `DbContext` per call through `IDbContextFactory`; per-user state lives in scoped (per-circuit) services.

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- SQL Server LocalDB (installed with Visual Studio), or any SQL Server instance
- Optional: an [OpenRouter API key](https://openrouter.ai/keys) for the AI features

### Clone

```bash
git clone https://github.com/al-safi04/AcademicPerformance.git
cd AcademicPerformance
```

### Create the database

The connection string in `AcademicPerformance.Web/appsettings.json` points to LocalDB. Apply the migrations, which also load the demo data (6 courses, 30 students, 4 teachers, files, quizzes, attempts and sections):

```bash
dotnet tool install --global dotnet-ef   # once
dotnet ef database update --project AcademicPerformance.Infrastructure --startup-project AcademicPerformance.Web
```

### Set the OpenRouter key (optional)

Keep the key in user secrets, never in `appsettings.json`:

```bash
cd AcademicPerformance.Web
dotnet user-secrets set "OpenRouter:ApiKey" "<your-openrouter-key>"
cd ..
```

ASP.NET Core loads user secrets only in the Development environment. Both launch profiles and Visual Studio set `ASPNETCORE_ENVIRONMENT=Development`, so a normal `dotnet run` picks the key up. Running the published build directly (Production) needs the key as the environment variable `OpenRouter__ApiKey`; otherwise the assistant runs in local fallback mode.

### Run

```bash
dotnet run --project AcademicPerformance.Web
```

Open http://localhost:5247 (or https://localhost:7041 with the `https` profile).

### Demo accounts

All seeded accounts use the password `123`:

| Role | Username |
|---|---|
| Admin | `admin` |
| Teacher | `teacher`, `teacher2`, `teacher3`, `teacher4` |
| Student | `student`, `s001` … `s030` |

The login page lists these accounts only when `"DemoMode": true` is set; by default it is on in Development and off otherwise. The demo accounts are for local use only and should be removed before any real deployment.

## Testing

```bash
dotnet test
```

157 unit tests cover the Application layer (use cases, quiz rules, analytics engine, rate limits, upload validation), the AI service prompts, Web localization resources and Markdown sanitizing (including XSS payloads). Tests use mocked repositories and need neither a database nor an API key. GitHub Actions builds the solution in Release with warnings as errors and runs the tests on every push and pull request to `master`.

## Security

- Passwords hashed with BCrypt; minimum length, account lockout and a per-client limit on failed logins.
- Sessions expire after 8 hours, checked on every navigation.
- Course files are served only through 30-minute access tokens.
- Uploads are checked by type, size and actual content (PDF signature, Office ZIP structure).
- Quiz deadlines are enforced on the server; late submissions are graded from the answers saved before the deadline.
- Correct answers stay hidden until the quiz closes.
- AI answers are rendered from Markdown with raw HTML disabled and then sanitized.
- Security headers: `X-Content-Type-Options`, `Referrer-Policy`, `X-Frame-Options`, `frame-ancestors`, `Permissions-Policy`; HSTS outside Development.
- Secrets are kept in user secrets or environment variables, never in the repository.

## Performance

Measured on a test database with 501 students, 20 courses, 2,082 enrollments and 5,000 quiz attempts: server-side work per page is about 16–44 ms with 5–12 queries, and the analytics page about 72 ms for a course with 112 students. The number of queries does not grow with the data (no N+1). All reads use `AsNoTracking`, aggregates are computed in SQL, and every foreign key and filter column is indexed. The analytics engine runs in memory and is roughly O(n²) in students: about 0.1 s for 112 students and 1.2–1.5 s for 500 students with 20 quizzes.

## Known limitations

- The Content Security Policy only sets `frame-ancestors 'self'` (no `script-src`, `object-src` or `base-uri`).
- Some read methods in the service layer rely on the page's access check instead of checking permissions themselves.
- File access tokens are bearer tokens and are not bound to the user.
- Login limits, AI rate limits and quiz drafts are kept in memory, so the app is meant to run on a single server. Behind a reverse proxy, forwarded headers must be configured for the per-client login limit to see the real IP.
- The analytics report is computed on each visit and is not cached.

## Bilingual UI and themes

The interface is Arabic-first with right-to-left layout, and can be switched to English with a left-to-right layout. All UI text comes from resource files; mixed Arabic/English text is wrapped in Unicode bidi isolates so names, codes and numbers display correctly in both directions. Light and dark themes are available on every page, and wide tables turn into cards on phones.

## License

Released under the [MIT License](LICENSE).
