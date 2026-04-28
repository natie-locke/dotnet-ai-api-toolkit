// Template 08: AI Middleware for ASP.NET Core
// Logs all AI requests, tracks costs, injects context, handles errors globally

using System.Collections.Concurrent;
using System.Diagnostics;

// === AI Request Log Entry ===

public record AIRequestLog(
    string RequestId,
    string Model,
    string Provider,
    int InputTokens,
    int OutputTokens,
    string? Error,
    long Ms,
    DateTime Timestamp,
    string? UserId,
    string? SessionId
);

// === AI Context (scoped per request) ===

public class AIContext
{
    public string? UserId { get; set; }
    public string? SessionId { get; set; }
    public ConcurrentDictionary<string, object> Items { get; } = new();
    public List<AIRequestLog> RequestHistory { get; } = new();
}

// === Cost Tracker Service ===

public class AICostTracker
{
    private readonly ConcurrentDictionary<string, TokenCost> _costs = new()
    {
        ["gpt-4o"] = new(15m, 60m),      // $15/M input, $60/M output
        ["gpt-4o-mini"] = new(0.15m, 0.6m),
        ["gpt-35-turbo"] = new(2.5m, 10m),
        ["claude-3-5-sonnet"] = new(3m, 15m),
        ["claude-3-haiku"] = new(0.25m, 1.25m),
    };

    public record TokenCost(decimal InputPerM, decimal OutputPerM);

    public decimal EstimateCost(string model, int inputTokens, int outputTokens)
    {
        if (!_costs.TryGetValue(model.ToLower(), out var cost)) return 0;
        return (inputTokens / 1_000_000m) * cost.InputPerM +
               (outputTokens / 1_000_000m) * cost.OutputPerM;
    }

    public void RegisterModel(string model, decimal inputPerM, decimal outputPerM)
    {
        _costs[model.ToLower()] = new TokenCost(inputPerM, outputPerM);
    }
}

// === AI Telemetry Service ===

public class AITelemetry
{
    private readonly AICostTracker _costTracker;
    private readonly ILogger<AITelemetry> _logger;

    public AICostTracker Costs => _costTracker;

    public AITelemetry(AICostTracker costTracker, ILogger<AITelemetry> logger)
    {
        _costTracker = costTracker;
        _logger = logger;
    }

    public async Task<T> TrackRequestAsync<T>(
        string provider,
        string model,
        int inputTokens,
        int outputTokens,
        long ms,
        string? error,
        Func<Task<T>> action)
    {
        var sw = Stopwatch.StartNew();
        T result;
        try
        {
            result = await action();
            sw.Stop();
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            throw;
        }
        finally
        {
            var cost = _costTracker.EstimateCost(model, inputTokens, outputTokens);
            _logger.LogInformation(
                "[AI] {Provider} {Model} | in={InputTokens} out={OutputTokens} | ${Cost:F4} | {Ms}ms | {Error}",
                provider, model, inputTokens, outputTokens, cost, sw.ElapsedMilliseconds, error ?? "ok");
        }
    }
}

// === Middleware ===

public class AIMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AIMiddleware> _logger;

    public AIMiddleware(RequestDelegate next, ILogger<AIMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, AIContext aiContext)
    {
        // Extract AI context from headers
        aiContext.UserId = context.Request.Headers["X-AI-User-Id"].FirstOrDefault();
        aiContext.SessionId = context.Request.Headers["X-AI-Session-Id"].FirstOrDefault();

        var sw = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            sw.Stop();
            _logger.LogDebug("[AI Request] {Method} {Path} {Status} {Ms}ms",
                context.Request.Method, context.Request.Path, context.Response.StatusCode, sw.ElapsedMilliseconds);
        }
    }
}

// === AI Client with Middleware Integration ===

public class AIMiddlewareClient
{
    private readonly HttpClient _http;
    private readonly AICostTracker _costTracker;
    private readonly ILogger<AIMiddlewareClient> _logger;

    public AIMiddlewareClient(HttpClient http, AICostTracker costTracker, ILogger<AIMiddlewareClient> logger)
    {
        _http = http;
        _costTracker = costTracker;
        _logger = logger;
    }

    public async Task<string> CompleteAsync(AIRequest request)
    {
        var sw = Stopwatch.StartNew();
        string? error = null;
        try
        {
            var response = await _http.PostAsJsonAsync(request.Url, request.Body);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadAsStringAsync();
            sw.Stop();

            var (inTok, outTok) = EstimateTokens(request.Body, result);
            var cost = _costTracker.EstimateCost(request.Model, inTok, outTok);

            _logger.LogInformation(
                "[AI] model={Model} in={In} out={Out} cost=${Cost:F4} {Ms}ms",
                request.Model, inTok, outTok, cost, sw.ElapsedMilliseconds);

            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            error = ex.Message;
            throw;
        }
    }

    private (int inTok, int outTok) EstimateTokens(object request, string response)
    {
        // Rough estimation: ~4 chars per token
        var inChars = System.Text.Json.JsonSerializer.Serialize(request).Length;
        var outChars = response.Length;
        return (inChars / 4, outChars / 4);
    }
}

public record AIRequest(string Url, string Model, object Body);

// === DI Registration ===

public static class AIExtensions
{
    public static IServiceCollection AddAIServices(this IServiceCollection services)
    {
        services.AddScoped<AIContext>();
        services.AddSingleton<AICostTracker>();
        services.AddSingleton<AITelemetry>();
        services.AddHttpClient<AIMiddlewareClient>();
        return services;
    }

    public static IApplicationBuilder UseAIMiddleware(this IApplicationBuilder app)
    {
        return app.UseMiddleware<AIMiddleware>();
    }
}

// === Usage ===

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAIServices();

var app = builder.Build();
app.UseAIMiddleware();

app.MapPost("/ai/chat", async (
    AIContext ctx,
    AIMiddlewareClient client,
    ChatRequest request) =>
{
    var response = await client.CompleteAsync(new(
        "https://api.openai.com/v1/chat/completions",
        "gpt-4o",
        request
    ));

    var chatResponse = System.Text.Json.JsonSerializer.Deserialize<ChatResponse>(response);
    return Results.Ok(chatResponse);
});

app.MapGet("/ai/costs", (AICostTracker tracker) =>
    tracker.Costs);

app.Run();
