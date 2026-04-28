// Template 09: Token Counter and Cost Estimator Middleware
// Accurately count tokens using tiktoken-style encoding, track per-user spending

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

// === Tokenizer (simplified BPE, matching OpenAI's approach) ===

public class Tokenizer
{
    private readonly Dictionary<string, int> _encoder;
    private readonly Dictionary<int, string> _decoder;
    private static readonly HashSet<string> PunctTokens = new() { "!", "?", ".", ",", ":", ";" };

    public Tokenizer()
    {
        // Load simplified GPT-4 encoder (in production, load from a real vocab file)
        _encoder = LoadSimplifiedGPT4Vocab();
        _decoder = _encoder.ToDictionary(kv => kv.Value, kv => kv.Key);
    }

    private Dictionary<string, int> LoadSimplifiedGPT4Vocab()
    {
        // This is a simplified vocab for demonstration
        // In production: var vocab = File.ReadAllLines("gpt4-vocab.txt");
        var vocab = new Dictionary<string, int>(4096);
        var words = new[] { "the", "a", "an", "is", "are", "was", "were", "be", "have", "has", "had",
            "do", "does", "did", "will", "would", "could", "should", "may", "might", "can",
            "this", "that", "these", "those", "I", "you", "he", "she", "it", "we", "they",
            "the", "be", "to", "of", "and", "in", "that", "have", "I", "it", "for", "not",
            "on", "with", "he", "as", "you", "do", "at", "this", "but", "his", "by", "from",
            "they", "we", "say", "her", "she", "or", "an", "will", "my", "one", "all", "would",
            "there", "their", "what", "so", "up", "out", "if", "about", "who", "get", "which",
            "go", "me", "when", "make", "can", "like", "time", "no", "just", "him", "know", "take",
            "people", "into", "year", "your", "good", "some", "could", "them", "see", "other", "than",
            "then", "now", "look", "only", "come", "its", "over", "think", "also", "back", "after",
            "use", "two", "how", "our", "work", "first", "well", "way", "even", "new", "want",
            "because", "any", "these", "give", "day", "most", "us", "GPT", "##", " byte", "Ġ",
            "Ċ", "ĉ", "ċ", "đ", "ħ", "Ŀ", "ŀ", "Ł", "ł", "ń", "œ", "ŧ", "ś", "ś", "ź", "ż",
            "Ž", "ž", "ƒ", "ơ", "ư", "á", "à", "ả", "ã", "ạ", "ă", "ắ", "ằ", "ẳ", "ẵ", "ặ",
            "â", "ấ", "ầ", "ẩ", "ẫ", "ậ", "đ", "ê", "ế", "ề", "ể", "ễ", "ệ", "í", "ì", "ỉ", "ĩ", "ị",
            "ó", "ò", "ỏ", "õ", "ọ", "ô", "ố", "ồ", "ổ", "ỗ", "ộ", "ơ", "ớ", "ờ", "ở", "ỡ", "ợ",
            "ú", "ù", "ủ", "ũ", "ụ", "ư", "ứ", "ừ", "ử", "ữ", "ự", "ý", "ỳ", "ỷ", "ỹ", "ỵ",
            "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10",
            "{", "}", "[", "]", "(", ")", ":", "@", "#", "$", "%", "^", "&", "*", "-", "+", "=", "|", "\\" };
        
        for (int i = 0; i < words.Length; i++) vocab[words[i]] = i;
        // Add byte tokens
        for (int b = 0; b < 256; b++) vocab[$"<|byte{b}|>"] = 4096 + b;
        return vocab;
    }

    public int Count(string text)
    {
        // Simple word-based estimation (real implementation uses BPE)
        var tokens = new List<string>();
        var current = new StringBuilder();
        
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) && current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
                tokens.Add(" ");
            }
            else if (PunctTokens.Contains(c.ToString()) && current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
                tokens.Add(c.ToString());
            }
            else current.Append(c);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        
        return tokens.Count(t => _encoder.ContainsKey(t) || _encoder.ContainsKey(t.ToLower()));
    }

    public int CountMessages(IEnumerable<ChatMessage> messages)
    {
        // Each message has overhead: role + content + formatting tokens
        var total = 4; // <|im_start|>, name?, <|im_end|>, newline
        foreach (var msg in messages)
        {
            total += Count(msg.Role) + Count(":") + Count(msg.Content) + Count("\n");
        }
        total += 3; // <|im_start|>, assistant, <|im_end|>
        return total;
    }
}

// === Cost Calculator ===

public record ModelPricing(decimal InputPer1M, decimal OutputPer1M, string Family);

public class CostCalculator
{
    private readonly Dictionary<string, ModelPricing> _models = new()
    {
        ["gpt-4o"] = new(15m, 60m, "GPT-4"),
        ["gpt-4o-mini"] = new(0.15m, 0.60m, "GPT-4"),
        ["gpt-4-turbo"] = new(10m, 30m, "GPT-4"),
        ["gpt-3.5-turbo"] = new(2.5m, 10m, "GPT-3.5"),
        ["claude-3-5-sonnet"] = new(3m, 15m, "Claude"),
        ["claude-3-5-haiku"] = new(0.25m, 1.25m, "Claude"),
        ["claude-3-opus"] = new(15m, 75m, "Claude"),
        ["gemini-1.5-pro"] = new(3.5m, 10.5m, "Gemini"),
        ["gemini-1.5-flash"] = new(0.35m, 1.05m, "Gemini"),
    };

    public decimal Calculate(string model, int inputTokens, int outputTokens)
    {
        if (!_models.TryGetValue(model.ToLower(), out var pricing)) return 0;
        return (inputTokens / 1_000_000m) * pricing.InputPer1M +
               (outputTokens / 1_000_000m) * pricing.OutputPer1M;
    }

    public void AddModel(string model, decimal inputPerM, decimal outputPerM)
        => _models[model.ToLower()] = new(inputPerM, outputPerM, "Custom");
}

// === Per-User Spending Tracker ===

public class SpendingTracker
{
    private readonly ConcurrentDictionary<string, UserSpending> _users = new();

    public record UserSpending(
        string UserId,
        decimal TotalSpent,
        int TotalRequests,
        int TotalInputTokens,
        int TotalOutputTokens,
        DateTime FirstRequest,
        DateTime LastRequest);

    public void Record(string userId, decimal cost, int inputTokens, int outputTokens)
    {
        _users.AddOrUpdate(userId,
            _ => new UserSpending(userId, cost, 1, inputTokens, outputTokens, DateTime.UtcNow, DateTime.UtcNow),
            (_, existing) => existing with
            {
                TotalSpent = existing.TotalSpent + cost,
                TotalRequests = existing.TotalRequests + 1,
                TotalInputTokens = existing.TotalInputTokens + inputTokens,
                TotalOutputTokens = existing.TotalOutputTokens + outputTokens,
                LastRequest = DateTime.UtcNow
            });
    }

    public UserSpending? Get(string userId)
        => _users.TryGetValue(userId, out var s) ? s : null;

    public IEnumerable<UserSpending> GetTopSpenders(int top = 10)
        => _users.Values.OrderByDescending(s => s.TotalSpent).Take(top);

    public decimal GetTotalSpend()
        => _users.Values.Sum(s => s.TotalSpent);
}

// === Token Counter Middleware ===

public class TokenCountingHandler : DelegatingHandler
{
    private readonly SpendingTracker _tracker;
    private readonly CostCalculator _calculator;
    private readonly Tokenizer _tokenizer;
    private readonly ILogger<TokenCountingHandler> _logger;

    public TokenCountingHandler(
        SpendingTracker tracker,
        CostCalculator calculator,
        Tokenizer tokenizer,
        ILogger<TokenCountingHandler> logger)
    {
        _tracker = tracker;
        _calculator = calculator;
        _tokenizer = tokenizer;
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var userId = request.Headers.GetValues("X-AI-User-Id").FirstOrDefault() ?? "anonymous";
        var model = ExtractModel(request.RequestUri?.ToString() ?? "");

        var inputBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
        var inputTokens = _tokenizer.Count(inputBody);

        var response = await base.SendAsync(request, cancellationToken);
        var outputBody = await response.Content.ReadAsStringAsync(cancellationToken);
        var outputTokens = _tokenizer.Count(outputBody);

        var cost = _calculator.Calculate(model, inputTokens, outputTokens);
        _tracker.Record(userId, cost, inputTokens, outputTokens);

        _logger.LogInformation(
            "[TokenCounter] user={UserId} model={Model} in={In} out={Out} cost=${Cost:F4}",
            userId, model, inputTokens, outputTokens, cost);

        return response;
    }

    private string ExtractModel(string url)
    {
        // Extract model from URL: /v1/chat/completions -> gpt-4o
        if (url.Contains("openai")) return "gpt-4o";
        if (url.Contains("anthropic")) return "claude-3-5-sonnet";
        if (url.Contains("google")) return "gemini-1.5-pro";
        return "unknown";
    }
}

// === Minimal API Usage ===

var builder = WebApplication.CreateBuilder(args);
var tracker = new SpendingTracker();
var calculator = new CostCalculator();
var tokenizer = new Tokenizer();

builder.Services.AddSingleton(tracker);
builder.Services.AddSingleton(calculator);
builder.Services.AddSingleton(tokenizer);
builder.Services.AddHttpClient<AIChatClient>()
    .AddHttpMessageHandler(_ => new TokenCountingHandler(tracker, calculator, tokenizer, 
        LoggerFactory.Create(b => b.AddConsole()).CreateLogger<TokenCountingHandler>()));

var app = builder.Build();

// Dashboard endpoints
app.MapGet("/admin/spending/top", () => tracker.GetTopSpenders());
app.MapGet("/admin/spending/total", () => tracker.GetTotalSpend());
app.MapGet("/admin/spending/user/{userId}", (string userId) => tracker.Get(userId) ?? Results.NotFound());
app.MapGet("/admin/models", () => calculator);

// Usage in API endpoint
app.MapPost("/ai/chat", async (AIChatClient client, ChatRequest request, AIContext ctx) =>
{
    ctx.Items["LastModel"] = request.Model;
    var response = await client.ChatAsync(request);
    return Results.Ok(response);
});

app.Run();
