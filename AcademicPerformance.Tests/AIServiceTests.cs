using System.Net;
using System.Text.Json;
using AcademicPerformance.Domain.Interfaces;
using AcademicPerformance.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using Moq.Protected;

namespace AcademicPerformance.Tests;

/// <summary>Checks what AIService sends to OpenRouter; the HTTP handler is mocked, so no real request is made.</summary>
public class AIServiceTests
{
    private const string FileText = "الخوارزمية هي سلسلة خطوات منتهية لحل مسألة.";
    private readonly List<JsonElement> _sentMessages = new();
    private HttpStatusCode _status = HttpStatusCode.OK;
    private string _reply = "ok";
    private string? _sentModel;

    private AIService CreateService(bool allowed = true, string? model = null)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage req, CancellationToken ct) =>
            {
                using var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                _sentModel = body.RootElement.GetProperty("model").GetString();
                _sentMessages.AddRange(body.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.Clone()));
                var json = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = _reply } } } });
                return new HttpResponseMessage(_status) { Content = new StringContent(json) };
            });

        var limiter = new Mock<IAiRateLimiter>();
        var wait = TimeSpan.FromMinutes(3);
        limiter.Setup(l => l.TryAcquire(It.IsAny<string>(), out wait)).Returns(allowed);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "test-key", ["OpenRouter:Model"] = model }).Build();
        return new AIService(config, new HttpClient(handler.Object), limiter.Object);
    }

    private string SystemPrompt => _sentMessages.First(m => m.GetProperty("role").GetString() == "system").GetProperty("content").GetString()!;
    private string LastUserPrompt => _sentMessages.Last(m => m.GetProperty("role").GetString() == "user").GetProperty("content").GetString()!;

    public static TheoryData<string> Actions() => new() { "summary", "explain", "chat" };

    private static Task<string> Run(AIService ai, string action, AILanguage lang) => action switch
    {
        "summary" => ai.SummarizeAsync("1", FileText, "lecture.pdf", lang),
        "explain" => ai.ExplainAsync("1", FileText, "lecture.pdf", lang, "الخوارزمية"),
        _ => ai.ChatAsync("1", "ما هي الخوارزمية؟", FileText, "lecture.pdf", lang)
    };

    [Theory]
    [InlineData(null, AIService.DefaultModel)]
    [InlineData("  ", AIService.DefaultModel)]
    [InlineData("deepseek/deepseek-chat", "deepseek/deepseek-chat")]
    public async Task Model_ComesFromConfig_OrDefaultsToTheFreeModel(string? configured, string expected)
    {
        await Run(CreateService(model: configured), "summary", AILanguage.Arabic);

        _sentModel.Should().Be(expected);
        AIService.DefaultModel.Should().EndWith(":free");
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task English_UiLanguage_AsksForAnAnswerInEnglish(string action)
    {
        await Run(CreateService(), action, AILanguage.English);

        SystemPrompt.Should().Contain("write your whole answer in English");
        SystemPrompt.Should().NotContain("بالعربية");
        LastUserPrompt.Should().Contain(action switch
        {
            "summary" => "academic summary",
            "explain" => "for a university student",
            _ => "Student's question"
        });
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Arabic_UiLanguage_AsksForAnAnswerInArabic(string action)
    {
        await Run(CreateService(), action, AILanguage.Arabic);

        SystemPrompt.Should().Contain("اكتب دائماً بالعربية الفصحى");
        SystemPrompt.Should().NotContain("in English");
    }

    [Fact]
    public async Task PracticeQuiz_FollowsTheDocumentLanguage_NotTheUiLanguage()
    {
        _reply = "{\"questions\":[{\"text\":\"Q1\",\"options\":[\"a\",\"b\",\"c\",\"d\"],\"correctIndex\":1}]}";

        var questions = await CreateService().GenerateQuizAsync("1", FileText, "lecture.pdf", 1, "صعب");

        questions.Should().ContainSingle().Which.CorrectAnswer.Should().Be("b");
        SystemPrompt.Should().Contain("same language as the file content").And.NotContain("اكتب دائماً بالعربية");
        LastUserPrompt.Should().Contain("صعبة");   // the internal Arabic difficulty value still selects the right level
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AIErrorKind.InvalidKey)]
    [InlineData(HttpStatusCode.PaymentRequired, AIErrorKind.NoCredit)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AIErrorKind.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, AIErrorKind.HttpError)]
    public async Task FailedRequest_ReportsAnErrorKindForTheUiToTranslate(HttpStatusCode status, AIErrorKind expected)
    {
        _status = status;

        var act = () => CreateService().SummarizeAsync("1", FileText, "lecture.pdf", AILanguage.English);

        var ex = (await act.Should().ThrowAsync<AIServiceException>()).Which;
        ex.Kind.Should().Be(expected);
        ex.StatusCode.Should().Be((int)status);
    }

    [Fact]
    public async Task OverTheUserLimit_NothingIsSent()
    {
        var act = () => CreateService(allowed: false).ExplainAsync("1", FileText, "lecture.pdf", AILanguage.English);

        var ex = (await act.Should().ThrowAsync<AIRateLimitException>()).Which;
        ex.Kind.Should().Be(AIErrorKind.RateLimited);
        ex.RetryAfter.Should().Be(TimeSpan.FromMinutes(3));
        _sentMessages.Should().BeEmpty();
    }
}
