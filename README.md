<div align="center">

# 🎓 Academic Performance Platform

**An AI-powered learning management and academic analytics platform for universities, built with Blazor and Clean Architecture.**

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-14-239120?style=for-the-badge&logo=csharp&logoColor=white)
![Blazor](https://img.shields.io/badge/Blazor-Server-512BD4?style=for-the-badge&logo=blazor&logoColor=white)
![MudBlazor](https://img.shields.io/badge/MudBlazor-9.11-594AE2?style=for-the-badge&logo=blazor&logoColor=white)
![EF Core](https://img.shields.io/badge/EF%20Core-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-LocalDB-CC2927?style=for-the-badge&logo=microsoftsqlserver&logoColor=white)
![OpenRouter](https://img.shields.io/badge/AI-OpenRouter-6566F1?style=for-the-badge&logo=openai&logoColor=white)
![xUnit](https://img.shields.io/badge/Tested%20with-xUnit-5E1F87?style=for-the-badge&logo=xunit&logoColor=white)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow?style=for-the-badge)](LICENSE)

[Features](#-features) •
[Architecture](#-architecture) •
[Getting Started](#-getting-started) •
[Demo Credentials](#-demo-credentials) •
[Screenshots](#-screenshots)

</div>

---

## 📖 About

**Academic Performance** is a university platform that connects **students**, **teachers**, and **administrators** in one place. Teachers share course material and run timed quizzes. Students study, take quizzes, and track their progress. An AI assistant helps everyone get more out of the course content.

What sets it apart is the **built-in learning analytics engine**. It's written in plain C# with no ML libraries, and it turns raw quiz results into useful insights: student clustering, grade prediction, anomaly detection, and per-topic mastery, all presented as an Arabic report.

The interface is **Arabic-first (RTL)**, with an **English** toggle and **light and dark themes**.

---

## ✨ Features

### 👨‍🎓 For Students
- 📊 **Personal dashboard** with active and upcoming quizzes and a performance-over-time chart
- 📚 **In-browser course viewer** for PDF, Word (`.docx`) and PowerPoint (`.pptx`) files
- ⏱️ **Timed quizzes** with a waiting room, countdown, auto-submit, and answer review once results are published
- 🕘 **Quiz history** with scores and feedback
- 📢 **Course announcements** with important-item highlighting

### 👩‍🏫 For Teachers
- 📁 **File management**: upload course material and extract its text automatically
- 🧠 **Quiz builder**: schedule quizzes with start and end dates, a duration, and controlled publishing of results
- 👥 **Student roster and results** for each course and section
- 📈 **Course analytics**: grade distribution and question difficulty
- 📢 **Announcements** to course students

### 🛡️ For Administrators
- 👥 **User management** for students, teachers, and admins
- 📚 **Course management** and an overview summary
- 🏫 **Sections**: create sections and assign students to them
- 🔗 **Enrollment matrix** to manage student–course enrollment at a glance

### 🤖 AI Assistant (OpenRouter)
- 📝 **Summarize** any course file
- 💡 **Explain** a file or a specific topic in it
- ❓ **Generate quizzes** from course content, with selectable difficulty, created in parallel batches
- 💬 **Chat with a file**: conversational Q&A based on the document's content

### 🔬 Smart Analytics Engine
Seven deterministic algorithms, implemented from scratch:

| Algorithm | Purpose |
|---|---|
| **K-Means clustering** | Groups students by performance profile |
| **Collaborative filtering** | Finds students with similar mistakes and forms weak-topic groups |
| **Predictive grade model** | Holt's linear trend forecasting, back-tested against real scores |
| **Anomaly detection** | Flags sudden drops and unusual patterns, with a risk level |
| **Rasch 1PL model** | Estimates student ability and question difficulty |
| **Topic mastery** | Measures how well the class understands each topic |
| **Report generator** | Produces a readable Arabic report with a class health index |

### 🔐 Security
- **BCrypt** password hashing, with automatic rehashing of old hashes
- **Token-protected file delivery**: files are served only with a valid access token that expires after 30 minutes
- **Per-circuit session state**: each user gets an isolated session
- API keys are kept in **User Secrets** or environment variables, never in source control

---

## 🏛️ Architecture

The solution follows **Clean Architecture**. Dependencies point inward, and the domain has no external dependencies.

```
┌───────────────────────────────────────────────────────────────────┐
│                     🌐 AcademicPerformance.Web                    │
│      Blazor Server UI · MudBlazor · Razor Components · DI setup   │
│              Pages · Layout · UserSession · FileAccessTokens      │
└──────────────────┬──────────────────────────────┬─────────────────┘
                   │                              │
                   ▼                              ▼
┌──────────────────────────────────┐  ┌─────────────────────────────┐
│  ⚙️ AcademicPerformance.         │  │  🗄️ AcademicPerformance.    │
│        Application               │  │        Infrastructure       │
│                                  │  │                             │
│  • AppState (use cases)          │  │  • AppDbContext (EF Core)   │
│  • AIAnalyticsEngine             │  │  • Repositories             │
│  • DTOs                          │  │  • Migrations & SeedData    │
│                                  │  │  • BCryptPasswordHasher     │
│                                  │  │  • AIService (OpenRouter)   │
│                                  │  │  • DocumentTextExtractor    │
└──────────────────┬───────────────┘  └──────────────┬──────────────┘
                   │                                 │
                   │      implements interfaces      │
                   ▼                                 ▼
        ┌─────────────────────────────────────────────────────┐
        │             🧩 AcademicPerformance.Domain           │
        │                                                     │
        │   Entities · Enums · Repository & Service Interfaces│
        │              (no external dependencies)             │
        └─────────────────────────────────────────────────────┘

        ┌─────────────────────────────────────────────────────┐
        │             🧪 AcademicPerformance.Tests            │
        │       xUnit · Moq · FluentAssertions · coverlet     │
        │         → tests the Application layer               │
        └─────────────────────────────────────────────────────┘
```

### 📂 Project Structure

```
AcademicPerformance/
├── AcademicPerformance.Domain/          # Entities, enums, interfaces
├── AcademicPerformance.Application/     # Business logic, analytics engine, DTOs
├── AcademicPerformance.Infrastructure/  # EF Core, repositories, AI & security services
├── AcademicPerformance.Web/             # Blazor Server front end
├── AcademicPerformance.Tests/           # Unit tests
└── AcademicPerformance.slnx             # Solution file
```

---

## 🚀 Getting Started

### Prerequisites

| Tool | Version |
|---|---|
| [.NET SDK](https://dotnet.microsoft.com/download) | 10.0 or later |
| SQL Server **LocalDB** (included with Visual Studio) or any SQL Server instance | 2019+ |
| [Visual Studio 2026](https://visualstudio.microsoft.com/) / Rider / VS Code | *optional* |
| [OpenRouter API key](https://openrouter.ai/keys) | *optional, for AI features* |

### 1️⃣ Clone the repository

```bash
git clone https://github.com/al-safi04/AcademicPerformance.git
cd AcademicPerformance
```

### 2️⃣ Configure the database

The default connection string in `AcademicPerformance.Web/appsettings.json` uses LocalDB:

```json
"ConnectionStrings": {
  "DefaultConnection": "Server=(localdb)\\mssqllocaldb;Database=AcademicPerformanceWebDb;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True"
}
```

To use a different SQL Server instance, change it there or override it with User Secrets.

### 3️⃣ Apply migrations

```bash
dotnet tool install --global dotnet-ef   # if not installed already
dotnet ef database update --project AcademicPerformance.Infrastructure --startup-project AcademicPerformance.Web
```

This creates the database and loads it with demo data: 6 courses, 30 students, 4 teachers, files, quizzes, attempts, and sections.

### 4️⃣ (Optional) Enable the AI assistant

Store your OpenRouter key with **User Secrets**. Never put it in `appsettings.json`:

```bash
cd AcademicPerformance.Web
dotnet user-secrets set "OpenRouter:ApiKey" "your-openrouter-api-key"
```

Optional settings (defaults shown):

```bash
dotnet user-secrets set "OpenRouter:Model"   "deepseek/deepseek-chat"
dotnet user-secrets set "OpenRouter:BaseUrl" "https://openrouter.ai/api/v1"
```

> 💡 Without a key, the app works normally and only the AI assistant features are turned off.

### 5️⃣ Run the app

```bash
dotnet run --project AcademicPerformance.Web
```

Then open **https://localhost:7041** (or **http://localhost:5247**).

### 🧪 Run the tests

```bash
dotnet test
```

---

## 🔑 Demo Credentials

All seeded accounts use the password **`123`**.

| Role | Username | Name |
|---|---|---|
| 🛡️ Admin | `admin` | System administrator |
| 👩‍🏫 Teacher | `teacher` | Dr. Ahmed |
| 👩‍🏫 Teacher | `teacher2` · `teacher3` · `teacher4` | Additional teachers |
| 👨‍🎓 Student | `student` | Sara |
| 👨‍🎓 Student | `s001` … `s030` | 30 seeded students with quiz history |

> ⚠️ These accounts are for **local demos only**. Change or remove them before any real deployment.

---

## 📸 Screenshots

| Login | My Courses |
|:---:|:---:|
| ![Login](docs/screenshots/login.png) | ![My Courses](docs/screenshots/home.png) |

| Student Dashboard | Course Viewer & AI Assistant |
|:---:|:---:|
| ![Student Dashboard](docs/screenshots/student-dashboard.png) | ![Course Viewer](docs/screenshots/course-viewer.png) |

| Taking a Quiz | Teacher Course Management |
|:---:|:---:|
| ![Quiz](docs/screenshots/take-quiz.png) | ![Teacher Course](docs/screenshots/teacher-course.png) |

| AI Analytics Report | Admin Panel |
|:---:|:---:|
| ![AI Analytics](docs/screenshots/ai-analytics.png) | ![Admin Panel](docs/screenshots/admin-panel.png) |

<div align="center">

**Dark Mode**

<img src="docs/screenshots/dark-mode.png" alt="Dark Mode" width="49%">

</div>

---

## 🛠️ Tech Stack

| Layer | Technology |
|---|---|
| **Front end** | Blazor Server (Interactive Server rendering), MudBlazor, custom CSS, JS interop |
| **Back end** | ASP.NET Core 10, C# |
| **Data** | Entity Framework Core 10, SQL Server / LocalDB |
| **AI** | OpenRouter API (default model: DeepSeek Chat) |
| **Security** | BCrypt.Net-Next, token-based file access |
| **Testing** | xUnit, Moq, FluentAssertions, coverlet |

---

## 🤝 Contributing

Contributions are welcome!

1. Fork the repository
2. Create a feature branch: `git checkout -b feature/amazing-feature`
3. Commit your changes: `git commit -m "Add amazing feature"`
4. Push the branch: `git push origin feature/amazing-feature`
5. Open a Pull Request

---

## 📄 License

This project is licensed under the **MIT License**. See the [LICENSE](LICENSE) file for details.

---

<div align="center">

Made with ❤️ by **Abd Alrhman Safi**

⭐ If you find this project useful, consider giving it a star!

</div>
