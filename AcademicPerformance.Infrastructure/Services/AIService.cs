using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AcademicPerformance.Domain.Entities;
using AcademicPerformance.Domain.Interfaces;
using Microsoft.Extensions.Configuration;

namespace AcademicPerformance.Infrastructure.Services;

/// <summary>Thrown with an Arabic, user-facing message when the AI provider call fails.</summary>
public class AIServiceException : Exception
{
    public bool IsTimeout { get; }
    public AIServiceException(string message, Exception? inner = null, bool isTimeout = false) : base(message, inner) => IsTimeout = isTimeout;
}

/// <summary>The user is over the AI request limit; nothing was sent to OpenRouter.</summary>
public class AIRateLimitException(TimeSpan retryAfter) : AIServiceException("تم تجاوز حد طلبات المساعد الذكي.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

/// <summary>One previous message of a chat; Role is "user" or "assistant".</summary>
public record ChatTurn(string Role, string Content);

/// <summary>
/// Course-file assistant backed by OpenRouter. Configuration:
/// OpenRouter:ApiKey (keep in user secrets / environment, never in appsettings.json),
/// OpenRouter:Model (default deepseek/deepseek-chat), OpenRouter:BaseUrl (default https://openrouter.ai/api/v1).
/// Every method accepts a CancellationToken so the UI can enforce its own time limit, and a userKey that is
/// checked against <see cref="IAiRateLimiter"/> before anything is sent (one user action = one request,
/// even when a quiz is generated as several batches).
/// </summary>
public class AIService
{
    public static readonly string[] Difficulties = { "سهل", "متوسط", "صعب", "مختلط" };

    private const int MaxContentChars = 12_000;
    private const int MaxHistoryTurns = 10;
    private const int ChatContextChunks = 4;
    /// <summary>Questions per request; larger quizzes are generated as parallel batches so each call stays short.</summary>
    private const int QuizBatchSize = 5;

    private const string SystemPrompt =
        "أنت مساعد أكاديمي جامعي متخصص. اكتب دائماً بالعربية الفصحى بأسلوب أكاديمي واضح ومنظم، " +
        "واستخدم العناوين والقوائم المرقمة عند الحاجة. اعتمد على محتوى الملف المرفق، ولا تخترع معلومات غير موجودة فيه؛ " +
        "وإذا لم تجد المعلومة فصرّح بذلك.";

    private readonly HttpClient _http;
    private readonly IAiRateLimiter _limiter;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly string _endpoint;

    public AIService(IConfiguration config, HttpClient http, IAiRateLimiter limiter)
    {
        _http = http;
        _limiter = limiter;
        _apiKey = config["OpenRouter:ApiKey"] ?? "";
        _model = string.IsNullOrWhiteSpace(config["OpenRouter:Model"]) ? "deepseek/deepseek-chat" : config["OpenRouter:Model"]!;
        var baseUrl = string.IsNullOrWhiteSpace(config["OpenRouter:BaseUrl"]) ? "https://openrouter.ai/api/v1" : config["OpenRouter:BaseUrl"]!;
        _endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);
    public string ModelName => _model;

    // ── Summary ──
    public Task<string> SummarizeAsync(string userKey, string fileContent, string fileName, CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        return CompleteAsync(new[] { User(
            $"اكتب ملخصاً أكاديمياً احترافياً للملف «{fileName}» بالبنية التالية تماماً:\n" +
            "1. **مقدمة**: فقرة قصيرة (2–3 جمل) تعرّف بموضوع الملف وأهميته.\n" +
            "2. **النقاط الرئيسية**: قائمة مرقمة من 5 إلى 8 نقاط، كل نقطة جملة أو جملتان.\n" +
            "3. **تفاصيل مهمة**: أبرز التعريفات أو الأمثلة أو الأرقام الواردة في الملف.\n" +
            "4. **خاتمة**: فقرة تربط الأفكار وتوضح ما يجب أن يتقنه الطالب.\n" +
            "5. **المصطلحات المفتاحية**: سطر واحد بالمصطلحات مفصولة بفواصل.\n\n" + Wrap(fileContent)) }, 0.3, ct);
    }

    // ── Explanation ──
    /// <param name="topic">Optional concept to focus on; when empty the main ideas of the file are explained.</param>
    public Task<string> ExplainAsync(string userKey, string fileContent, string fileName, string? topic = null, CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        var focus = string.IsNullOrWhiteSpace(topic)
            ? $"اشرح المفاهيم الأساسية في الملف «{fileName}» شرحاً تفصيلياً"
            : $"اشرح «{topic.Trim()}» كما يرد في الملف «{fileName}» شرحاً تفصيلياً";
        return CompleteAsync(new[] { User(
            $"{focus} لطالب جامعي، باتباع ما يلي:\n" +
            "- ابدأ بتعريف مبسط لكل مفهوم.\n" +
            "- وضّح كيف يعمل أو لماذا هو مهم، خطوة بخطوة.\n" +
            "- أعطِ مثالاً تطبيقياً واقعياً لكل مفهوم.\n" +
            "- اذكر خطأً شائعاً يقع فيه الطلاب وكيف يُتجنب.\n" +
            "- اختم بثلاثة أسئلة قصيرة للمراجعة الذاتية.\n\n" + Wrap(fileContent)) }, 0.4, ct);
    }

    // ── Quiz ──
    /// <param name="difficulty">One of <see cref="Difficulties"/>: سهل / متوسط / صعب / مختلط.</param>
    public async Task<List<QuizQuestion>> GenerateQuizAsync(string userKey, string fileContent, string fileName, int questionCount,
        string difficulty = "متوسط", CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        questionCount = Math.Clamp(questionCount, 1, 20);
        if (!Difficulties.Contains(difficulty)) difficulty = "متوسط";
        var level = difficulty switch
        {
            "سهل" => "سهلة: تقيس التذكر والفهم المباشر للتعريفات.",
            "صعب" => "صعبة: تقيس التحليل والتطبيق والمقارنة، بخيارات خاطئة مقنعة.",
            "مختلط" => "متدرجة: نحو ثلثها سهل وثلثها متوسط وثلثها صعب.",
            _ => "متوسطة: تقيس الفهم والتطبيق المباشر."
        };
        // Each request asks for at most 5 questions (≈15 s). Bigger quizzes run as parallel batches,
        // each focused on a different slice of the file so the questions do not repeat.
        int batches = (questionCount + QuizBatchSize - 1) / QuizBatchSize;
        var slices = SliceContent(fileContent, batches);
        var tasks = Enumerable.Range(0, batches).Select(b =>
        {
            int n = Math.Min(QuizBatchSize, questionCount - b * QuizBatchSize);
            var focus = batches > 1 ? $"\nهذه الدفعة رقم {b + 1} من {batches}: ركّز على المقطع المرفق فقط ولا تكرر أسئلة عامة." : "";
            var prompt =
                $"أنشئ {n} سؤال اختيار من متعدد من محتوى الملف «{fileName}». مستوى الصعوبة: {level}{focus}\n" +
                "القواعد: لكل سؤال أربعة خيارات مختلفة وإجابة صحيحة واحدة فقط؛ لا تكرر الأسئلة؛ اجعل الخيارات الخاطئة معقولة؛ " +
                "لا تستخدم «جميع ما سبق» أو «لا شيء مما سبق».\n" +
                "أعد JSON فقط دون أي نص قبله أو بعده، بالصيغة التالية تماماً:\n" +
                "{\"questions\":[{\"text\":\"نص السؤال\",\"options\":[\"خيار 1\",\"خيار 2\",\"خيار 3\",\"خيار 4\"],\"correctIndex\":0}]}\n\n" +
                Wrap(slices[b]);
            return CompleteAsync(new[] { User(prompt) }, 0.5, ct);
        }).ToList();

        var raws = await Task.WhenAll(tasks);
        var questions = raws.SelectMany(ParseQuiz)
            .GroupBy(q => q.Text).Select(g => g.First())          // drop duplicates across batches
            .Take(questionCount)
            .Select((q, i) => { q.Order = i + 1; return q; })
            .ToList();
        if (questions.Count == 0) throw new AIServiceException("تعذّر قراءة الأسئلة التي أنشأها النموذج. حاول مرة أخرى.");
        return questions;
    }

    /// <summary>Splits the content into <paramref name="parts"/> consecutive slices by paragraph (whole content when short).</summary>
    private static List<string> SliceContent(string content, int parts)
    {
        content ??= "";
        if (parts <= 1) return new() { content };
        var paragraphs = Regex.Split(content, @"\n\s*\n").Where(p => p.Trim().Length > 0).ToList();
        if (paragraphs.Count < parts) return Enumerable.Repeat(content, parts).ToList();
        int per = (int)Math.Ceiling(paragraphs.Count / (double)parts);
        return Enumerable.Range(0, parts)
            .Select(i => string.Join("\n\n", paragraphs.Skip(i * per).Take(per)))
            .Select(slice => slice.Length > 0 ? slice : content)
            .ToList();
    }

    // ── Chat (retrieval-augmented) ──
    /// <summary>
    /// Finds the passages of the file most related to the question and sends only those as context.
    /// When nothing in the file matches, the model is told so and answers generally while saying it is not from the file.
    /// </summary>
    public Task<string> ChatAsync(string userKey, string userQuestion, string fileContent, string fileName,
        IReadOnlyList<ChatTurn>? conversationHistory = null, CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        var (passages, relevant) = Retrieve(fileContent, userQuestion, ChatContextChunks);
        var context = relevant
            ? "مقاطع من الملف ذات صلة بالسؤال:\n" + string.Join("\n---\n", passages.Select((p, i) => $"[{i + 1}] {p}"))
            : "لم يُعثر في الملف على مقاطع مرتبطة مباشرة بهذا السؤال.";
        var instruction = relevant
            ? "أجب اعتماداً على المقاطع أعلاه أولاً، واذكر رقم المقطع بين قوسين مربعين عند الاستشهاد. إن لم تكفِ المقاطع فوضّح ذلك."
            : "إن كان السؤال عاماً أو خارج موضوع الملف فأجب إجابة عامة مختصرة ودقيقة، وابدأ إجابتك بعبارة: «هذا السؤال غير مغطّى في الملف، لكن بشكل عام:».";

        var messages = new List<object>
        {
            new { role = "system", content = $"{SystemPrompt}\nأنت الآن في محادثة مع طالب حول الملف «{fileName}». اجعل إجاباتك مركّزة ولا تتجاوز 250 كلمة ما لم يُطلب غير ذلك." }
        };
        foreach (var turn in (conversationHistory ?? Array.Empty<ChatTurn>()).TakeLast(MaxHistoryTurns))
            messages.Add(new { role = turn.Role == "assistant" ? "assistant" : "user", content = turn.Content });
        messages.Add(new { role = "user", content = $"{context}\n\n{instruction}\n\nسؤال الطالب: {userQuestion.Trim()}" });

        return SendAsync(messages, 0.4, ct);
    }

    // ── Retrieval: keyword overlap on Arabic-normalised tokens ──

    internal static (List<string> passages, bool relevant) Retrieve(string content, string question, int take)
    {
        var chunks = Chunk(content);
        var qTerms = Tokens(question).ToHashSet();
        if (chunks.Count == 0 || qTerms.Count == 0) return (new(), false);

        var scored = chunks
            .Select((text, i) => (text, i, score: Tokens(text).Distinct().Count(qTerms.Contains)))
            .OrderByDescending(x => x.score).ThenBy(x => x.i)
            .ToList();
        // Relevant when at least one meaningful question term (or a third of them) appears in the best passage.
        int best = scored[0].score;
        bool relevant = best >= Math.Max(1, (int)Math.Ceiling(qTerms.Count / 3.0));
        var picked = scored.Where(x => x.score > 0).Take(take).OrderBy(x => x.i).Select(x => x.text).ToList();
        return (picked, relevant && picked.Count > 0);
    }

    private static List<string> Chunk(string content)
    {
        var paragraphs = Regex.Split(content.Replace("\r\n", "\n"), @"\n\s*\n")
            .Select(p => p.Trim()).Where(p => p.Length > 0);
        var chunks = new List<string>();
        foreach (var p in paragraphs)
        {
            // Long paragraphs are cut at sentence ends to ~700 characters.
            if (p.Length <= 900) { chunks.Add(p); continue; }
            var sb = new StringBuilder();
            foreach (var sentence in Regex.Split(p, @"(?<=[\.\؟\?\!])\s+"))
            {
                if (sb.Length + sentence.Length > 700 && sb.Length > 0) { chunks.Add(sb.ToString().Trim()); sb.Clear(); }
                sb.Append(sentence).Append(' ');
            }
            if (sb.Length > 0) chunks.Add(sb.ToString().Trim());
        }
        return chunks;
    }

    private static readonly HashSet<string> StopWords = new()
    {
        "في", "من", "على", "الى", "عن", "ما", "ماذا", "هل", "هو", "هي", "ان", "او", "مع", "هذا", "هذه", "ذلك", "التي", "الذي",
        "كيف", "لماذا", "متى", "اين", "كان", "تكون", "يكون", "بين", "كل", "اي", "اشرح", "وضح", "عرف", "the", "and", "what", "how", "is"
    };

    private static IEnumerable<string> Tokens(string text)
    {
        foreach (Match m in Regex.Matches(Normalize(text), @"[\p{L}\p{N}]+"))
        {
            var t = m.Value;
            if (t.Length > 3 && t.StartsWith("ال")) t = t[2..];               // definite article
            if (t.Length > 3 && (t[0] == 'و' || t[0] == 'ب') && t[1] == 'ا' && t[2] == 'ل') t = t[3..]; // و/ب + ال
            if (t.Length < 2 || StopWords.Contains(t)) continue;
            yield return t;
        }
    }

    private static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.ToLowerInvariant())
        {
            if (ch >= 'ً' && ch <= 'ْ' || ch == 'ـ') continue;  // diacritics, tatweel
            sb.Append(ch switch { 'أ' or 'إ' or 'آ' => 'ا', 'ة' => 'ه', 'ى' => 'ي', _ => ch });
        }
        return sb.ToString();
    }

    // ── Plumbing ──

    private void EnsureWithinLimit(string userKey)
    {
        if (!_limiter.TryAcquire(userKey, out var retryAfter)) throw new AIRateLimitException(retryAfter);
    }

    private static object User(string content) => new { role = "user", content };

    private static string Wrap(string content)
    {
        var text = string.IsNullOrWhiteSpace(content) ? "(لا يتوفر نص مستخرج من هذا الملف)" : content.Trim();
        if (text.Length > MaxContentChars) text = text[..MaxContentChars] + "\n…(تم اختصار بقية المحتوى)";
        return $"--- محتوى الملف ---\n{text}\n--- نهاية المحتوى ---";
    }

    private Task<string> CompleteAsync(IEnumerable<object> userMessages, double temperature, CancellationToken ct)
    {
        var messages = new List<object> { new { role = "system", content = SystemPrompt } };
        messages.AddRange(userMessages);
        return SendAsync(messages, temperature, ct);
    }

    private async Task<string> SendAsync(List<object> messages, double temperature, CancellationToken ct)
    {
        if (!IsConfigured) throw new AIServiceException("لم يتم إعداد مفتاح OpenRouter بعد.");

        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = JsonContent.Create(new { model = _model, temperature, messages })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        req.Headers.TryAddWithoutValidation("X-Title", "Academic Performance");

        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (OperationCanceledException e)
        {
            // Either the caller's token (UI limit) or HttpClient.Timeout fired.
            throw new AIServiceException("انتهت مهلة انتظار رد المساعد الذكي.", e, isTimeout: true);
        }
        catch (HttpRequestException e) { throw new AIServiceException("تعذّر الاتصال بخدمة الذكاء الاصطناعي. تحقق من الاتصال بالإنترنت.", e); }

        using (res)
        {
            string body;
            try { body = await res.Content.ReadAsStringAsync(ct); }
            catch (OperationCanceledException e) { throw new AIServiceException("انتهت مهلة انتظار رد المساعد الذكي.", e, isTimeout: true); }

            if (!res.IsSuccessStatusCode)
                throw new AIServiceException(res.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "مفتاح OpenRouter غير صالح.",
                    HttpStatusCode.PaymentRequired => "رصيد حساب OpenRouter غير كافٍ.",
                    HttpStatusCode.TooManyRequests => "تم تجاوز حد الطلبات، حاول بعد قليل.",
                    HttpStatusCode.BadRequest => "رفضت الخدمة الطلب (قد يكون محتوى الملف طويلاً جداً).",
                    _ when (int)res.StatusCode >= 500 => "خدمة الذكاء الاصطناعي غير متاحة مؤقتاً، حاول بعد قليل.",
                    _ => $"خطأ من خدمة الذكاء الاصطناعي ({(int)res.StatusCode})."
                });

            try
            {
                using var doc = JsonDocument.Parse(body);
                var text = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                if (string.IsNullOrWhiteSpace(text)) throw new AIServiceException("أعاد النموذج رداً فارغاً.");
                return text.Trim();
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                throw new AIServiceException("رد غير متوقع من خدمة الذكاء الاصطناعي.", e);
            }
        }
    }

    /// <summary>Accepts the JSON object (or a bare array), tolerating ```json fences and surrounding text.</summary>
    internal static List<QuizQuestion> ParseQuiz(string raw)
    {
        int objStart = raw.IndexOf('{'), arrStart = raw.IndexOf('[');
        bool isArray = arrStart >= 0 && (objStart < 0 || arrStart < objStart);
        int start = isArray ? arrStart : objStart;
        int end = isArray ? raw.LastIndexOf(']') : raw.LastIndexOf('}');
        if (start < 0 || end <= start) return new();

        try
        {
            using var doc = JsonDocument.Parse(raw[start..(end + 1)]);
            var items = isArray ? doc.RootElement
                : doc.RootElement.TryGetProperty("questions", out var q) ? q : default;
            if (items.ValueKind != JsonValueKind.Array) return new();

            var list = new List<QuizQuestion>();
            foreach (var item in items.EnumerateArray())
            {
                var text = item.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : null;
                // Keep options exactly as returned: dropping blanks/duplicates would shift correctIndex.
                var options = item.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array
                    ? o.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()!.Trim() : "").ToList()
                    : new List<string>();
                int correct = item.TryGetProperty("correctIndex", out var c) && c.TryGetInt32(out var ci) ? ci : -1;
                bool malformed = options.Any(x => x == "") || options.Distinct().Count() != options.Count;
                if (string.IsNullOrEmpty(text) || options.Count < 2 || malformed || correct < 0 || correct >= options.Count) continue;
                if (list.Any(x => x.Text == text)) continue; // duplicate question
                list.Add(new QuizQuestion { Order = list.Count + 1, Text = text, Options = options, CorrectAnswer = options[correct] });
            }
            return list;
        }
        catch (JsonException) { return new(); }
    }
}
