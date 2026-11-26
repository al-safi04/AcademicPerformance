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

/// <summary>Why an AI call failed; the UI turns it into a message in the user's language.</summary>
public enum AIErrorKind
{
    NotConfigured, Timeout, Network, InvalidKey, NoCredit, ProviderRateLimit, BadRequest, Unavailable, HttpError,
    EmptyReply, UnexpectedReply, QuizUnreadable, RateLimited
}

/// <summary>
/// Thrown when the AI provider call fails. <see cref="Kind"/> (plus <see cref="StatusCode"/> for
/// <see cref="AIErrorKind.HttpError"/>) is what the UI localizes; Message is an English text for logs.
/// </summary>
public class AIServiceException : Exception
{
    public AIErrorKind Kind { get; }
    public int? StatusCode { get; }
    public bool IsTimeout => Kind == AIErrorKind.Timeout;
    public AIServiceException(AIErrorKind kind, string message, Exception? inner = null, int? statusCode = null) : base(message, inner)
    {
        Kind = kind;
        StatusCode = statusCode;
    }
}

/// <summary>The user is over the AI request limit; nothing was sent to OpenRouter.</summary>
public class AIRateLimitException(TimeSpan retryAfter) : AIServiceException(AIErrorKind.RateLimited, "AI request limit reached.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

/// <summary>One previous message of a chat; Role is "user" or "assistant".</summary>
public record ChatTurn(string Role, string Content);

/// <summary>Language the assistant answers in (the UI language).</summary>
public enum AILanguage { Arabic, English }

/// <summary>
/// Course-file assistant backed by OpenRouter. Configuration:
/// OpenRouter:ApiKey (keep in user secrets / environment, never in appsettings.json),
/// OpenRouter:Model (default <see cref="DefaultModel"/>), OpenRouter:BaseUrl (default https://openrouter.ai/api/v1).
/// Every method accepts a CancellationToken so the UI can enforce its own time limit, and a userKey that is
/// checked against <see cref="IAiRateLimiter"/> before anything is sent (one user action = one request,
/// even when a quiz is generated as several batches).
/// </summary>
public class AIService
{
    /// <summary>
    /// A free OpenRouter model (no credit needed; free models have daily request limits, which surface as
    /// <see cref="AIErrorKind.ProviderRateLimit"/>). Gemma handles Arabic well and answers without a long reasoning phase.
    /// </summary>
    public const string DefaultModel = "google/gemma-4-31b-it:free";

    public static readonly string[] Difficulties = { "سهل", "متوسط", "صعب", "مختلط" };

    private const int MaxContentChars = 12_000;
    private const int MaxHistoryTurns = 10;
    private const int ChatContextChunks = 4;
    /// <summary>Questions per request; larger quizzes are generated as parallel batches so each call stays short.</summary>
    private const int QuizBatchSize = 5;

    private const string ArabicSystemPrompt =
        "أنت مساعد أكاديمي جامعي متخصص. اكتب دائماً بالعربية الفصحى بأسلوب أكاديمي واضح ومنظم، " +
        "واستخدم العناوين والقوائم المرقمة عند الحاجة. اعتمد على محتوى الملف المرفق، ولا تخترع معلومات غير موجودة فيه؛ " +
        "وإذا لم تجد المعلومة فصرّح بذلك.";

    // Seed files are mostly Arabic, so the English prompt says explicitly to answer in English anyway.
    private const string EnglishSystemPrompt =
        "You are a specialised university academic assistant. Always write in clear, well-organised academic English, " +
        "using headings and numbered lists where helpful. Rely on the attached file content and do not invent information " +
        "that is not in it; if the information is missing, say so. The file may be written in another language — " +
        "still write your whole answer in English.";

    // Practice quizzes follow the document's language, whatever the UI language is.
    private const string QuizSystemPrompt =
        "أنت مساعد أكاديمي جامعي متخصص. اعتمد على محتوى الملف المرفق، ولا تخترع معلومات غير موجودة فيه. " +
        "اكتب الأسئلة والخيارات بلغة محتوى الملف نفسها (Write the questions and options in the same language as the file content).";

    private static string SystemPrompt(AILanguage lang) => lang == AILanguage.English ? EnglishSystemPrompt : ArabicSystemPrompt;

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
        _model = string.IsNullOrWhiteSpace(config["OpenRouter:Model"]) ? DefaultModel : config["OpenRouter:Model"]!.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(config["OpenRouter:BaseUrl"]) ? "https://openrouter.ai/api/v1" : config["OpenRouter:BaseUrl"]!;
        _endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey);
    public string ModelName => _model;

    // ── Summary ──
    public Task<string> SummarizeAsync(string userKey, string fileContent, string fileName, AILanguage language, CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        var prompt = language == AILanguage.English
            ? $"Write a professional academic summary of the file \"{fileName}\" with exactly this structure:\n" +
              "1. **Introduction**: a short paragraph (2–3 sentences) introducing the topic of the file and why it matters.\n" +
              "2. **Key points**: a numbered list of 5 to 8 points, one or two sentences each.\n" +
              "3. **Important details**: the main definitions, examples or figures in the file.\n" +
              "4. **Conclusion**: a paragraph linking the ideas and stating what the student should master.\n" +
              "5. **Key terms**: one line of terms separated by commas.\n\n"
            : $"اكتب ملخصاً أكاديمياً احترافياً للملف «{fileName}» بالبنية التالية تماماً:\n" +
              "1. **مقدمة**: فقرة قصيرة (2–3 جمل) تعرّف بموضوع الملف وأهميته.\n" +
              "2. **النقاط الرئيسية**: قائمة مرقمة من 5 إلى 8 نقاط، كل نقطة جملة أو جملتان.\n" +
              "3. **تفاصيل مهمة**: أبرز التعريفات أو الأمثلة أو الأرقام الواردة في الملف.\n" +
              "4. **خاتمة**: فقرة تربط الأفكار وتوضح ما يجب أن يتقنه الطالب.\n" +
              "5. **المصطلحات المفتاحية**: سطر واحد بالمصطلحات مفصولة بفواصل.\n\n";
        return CompleteAsync(SystemPrompt(language), User(prompt + Wrap(fileContent)), 0.3, ct);
    }

    // ── Explanation ──
    /// <param name="topic">Optional concept to focus on; when empty the main ideas of the file are explained.</param>
    public Task<string> ExplainAsync(string userKey, string fileContent, string fileName, AILanguage language, string? topic = null,
        CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        string prompt;
        if (language == AILanguage.English)
        {
            var focus = string.IsNullOrWhiteSpace(topic)
                ? $"Explain the core concepts of the file \"{fileName}\" in detail"
                : $"Explain \"{topic.Trim()}\" as it appears in the file \"{fileName}\" in detail";
            prompt = $"{focus} for a university student, as follows:\n" +
                     "- Start with a simple definition of each concept.\n" +
                     "- Show how it works or why it matters, step by step.\n" +
                     "- Give a realistic, practical example for each concept.\n" +
                     "- Mention a common mistake students make and how to avoid it.\n" +
                     "- End with three short self-review questions.\n\n";
        }
        else
        {
            var focus = string.IsNullOrWhiteSpace(topic)
                ? $"اشرح المفاهيم الأساسية في الملف «{fileName}» شرحاً تفصيلياً"
                : $"اشرح «{topic.Trim()}» كما يرد في الملف «{fileName}» شرحاً تفصيلياً";
            prompt = $"{focus} لطالب جامعي، باتباع ما يلي:\n" +
                     "- ابدأ بتعريف مبسط لكل مفهوم.\n" +
                     "- وضّح كيف يعمل أو لماذا هو مهم، خطوة بخطوة.\n" +
                     "- أعطِ مثالاً تطبيقياً واقعياً لكل مفهوم.\n" +
                     "- اذكر خطأً شائعاً يقع فيه الطلاب وكيف يُتجنب.\n" +
                     "- اختم بثلاثة أسئلة قصيرة للمراجعة الذاتية.\n\n";
        }
        return CompleteAsync(SystemPrompt(language), User(prompt + Wrap(fileContent)), 0.4, ct);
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
                "اكتب نص الأسئلة والخيارات بلغة محتوى الملف نفسها، حتى لو كانت هذه التعليمات بلغة أخرى.\n" +
                "أعد JSON فقط دون أي نص قبله أو بعده، بالصيغة التالية تماماً:\n" +
                "{\"questions\":[{\"text\":\"...\",\"options\":[\"...\",\"...\",\"...\",\"...\"],\"correctIndex\":0}]}\n\n" +
                Wrap(slices[b]);
            return CompleteAsync(QuizSystemPrompt, User(prompt), 0.5, ct);
        }).ToList();

        var raws = await Task.WhenAll(tasks);
        var questions = raws.SelectMany(ParseQuiz)
            .GroupBy(q => q.Text).Select(g => g.First())          // drop duplicates across batches
            .Take(questionCount)
            .Select((q, i) => { q.Order = i + 1; return q; })
            .ToList();
        if (questions.Count == 0) throw new AIServiceException(AIErrorKind.QuizUnreadable, "Could not parse the generated questions.");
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
    public Task<string> ChatAsync(string userKey, string userQuestion, string fileContent, string fileName, AILanguage language,
        IReadOnlyList<ChatTurn>? conversationHistory = null, CancellationToken ct = default)
    {
        EnsureWithinLimit(userKey);
        bool en = language == AILanguage.English;
        var (passages, relevant) = Retrieve(fileContent, userQuestion, ChatContextChunks);
        var numbered = string.Join("\n---\n", passages.Select((p, i) => $"[{i + 1}] {p}"));
        string context, instruction, system, question;
        if (en)
        {
            context = relevant ? "Passages from the file related to the question:\n" + numbered
                               : "No passages in the file relate directly to this question.";
            instruction = relevant
                ? "Answer from the passages above first, citing the passage number in square brackets. If the passages are not enough, say so."
                : "If the question is general or outside the topic of the file, give a short, accurate general answer and start it with: \"This question is not covered in the file, but in general:\".";
            system = $"{EnglishSystemPrompt}\nYou are now chatting with a student about the file \"{fileName}\". Keep answers focused and under 250 words unless asked otherwise.";
            question = $"Student's question: {userQuestion.Trim()}";
        }
        else
        {
            context = relevant ? "مقاطع من الملف ذات صلة بالسؤال:\n" + numbered
                               : "لم يُعثر في الملف على مقاطع مرتبطة مباشرة بهذا السؤال.";
            instruction = relevant
                ? "أجب اعتماداً على المقاطع أعلاه أولاً، واذكر رقم المقطع بين قوسين مربعين عند الاستشهاد. إن لم تكفِ المقاطع فوضّح ذلك."
                : "إن كان السؤال عاماً أو خارج موضوع الملف فأجب إجابة عامة مختصرة ودقيقة، وابدأ إجابتك بعبارة: «هذا السؤال غير مغطّى في الملف، لكن بشكل عام:».";
            system = $"{ArabicSystemPrompt}\nأنت الآن في محادثة مع طالب حول الملف «{fileName}». اجعل إجاباتك مركّزة ولا تتجاوز 250 كلمة ما لم يُطلب غير ذلك.";
            question = $"سؤال الطالب: {userQuestion.Trim()}";
        }

        var messages = new List<object> { new { role = "system", content = system } };
        foreach (var turn in (conversationHistory ?? Array.Empty<ChatTurn>()).TakeLast(MaxHistoryTurns))
            messages.Add(new { role = turn.Role == "assistant" ? "assistant" : "user", content = turn.Content });
        messages.Add(new { role = "user", content = $"{context}\n\n{instruction}\n\n{question}" });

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

    private Task<string> CompleteAsync(string systemPrompt, object userMessage, double temperature, CancellationToken ct) =>
        SendAsync(new List<object> { new { role = "system", content = systemPrompt }, userMessage }, temperature, ct);

    private async Task<string> SendAsync(List<object> messages, double temperature, CancellationToken ct)
    {
        if (!IsConfigured) throw new AIServiceException(AIErrorKind.NotConfigured, "OpenRouter API key is not configured.");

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
            throw new AIServiceException(AIErrorKind.Timeout, "The AI request timed out.", e);
        }
        catch (HttpRequestException e) { throw new AIServiceException(AIErrorKind.Network, "Could not reach the AI service.", e); }

        using (res)
        {
            string body;
            try { body = await res.Content.ReadAsStringAsync(ct); }
            catch (OperationCanceledException e) { throw new AIServiceException(AIErrorKind.Timeout, "The AI request timed out.", e); }

            if (!res.IsSuccessStatusCode)
            {
                int status = (int)res.StatusCode;
                var kind = res.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => AIErrorKind.InvalidKey,
                    HttpStatusCode.PaymentRequired => AIErrorKind.NoCredit,
                    HttpStatusCode.TooManyRequests => AIErrorKind.ProviderRateLimit,
                    HttpStatusCode.BadRequest => AIErrorKind.BadRequest,
                    _ when status >= 500 => AIErrorKind.Unavailable,
                    _ => AIErrorKind.HttpError
                };
                throw new AIServiceException(kind, $"AI service returned HTTP {status}.", statusCode: status);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var text = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                if (string.IsNullOrWhiteSpace(text)) throw new AIServiceException(AIErrorKind.EmptyReply, "The model returned an empty reply.");
                return text.Trim();
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                throw new AIServiceException(AIErrorKind.UnexpectedReply, "Unexpected reply from the AI service.", e);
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
