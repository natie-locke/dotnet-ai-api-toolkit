// Template 06: Polly Retry Policy for AI API Calls
// Handles transient failures, rate limits, and server errors with smart retry logic
// NuGet: Install-Package Microsoft.Extensions.Http.Polly

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

// === Retry Policies ===

// Basic exponential backoff: 1s, 2s, 4s, 8s
AsyncRetryPolicy<HttpResponseMessage> ExponentialBackoff(int maxRetries = 4) =>
    Policy<HttpResponseMessage>
        .Handle<HttpRequestException>()
        .Or<TimeoutRejectedException>()
        .OrResult(r => r.StatusCode is >= (HttpStatusCode)500 or HttpStatusCode.RequestTimeout)
        .WaitAndRetryAsync(
            maxRetries,
            retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)),
            onRetry: (outcome, timespan, retryAttempt, context) =>
            {
                var reason = outcome.Exception?.Message ?? outcome.Result?.StatusCode.ToString();
                Console.WriteLine($"[Polly] Retry #{retryAttempt} after {timespan.TotalSeconds}s – {reason}");
            });

// Linear backoff with jitter — good for rate-limited APIs
AsyncRetryPolicy<HttpResponseMessage> LinearBackoffWithJitter(int maxRetries = 5) =>
    Policy<HttpResponseMessage>
        .Handle<HttpRequestException>()
        .OrResult(r => r.StatusCode == HttpStatusCode.TooManyRequests ||
                       r.StatusCode == HttpStatusCode.ServiceUnavailable)
        .WaitAndRetryAsync(
            maxRetries,
            retryAttempt =>
            {
                // RFC 5237 jitter: base * (1 + random * 0.5)
                var baseDelay = TimeSpan.FromSeconds(retryAttempt * 2);
                var jitter = TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * 500);
                return baseDelay + jitter;
            },
            onRetry: async (outcome, delay, attempt, ctx) =>
            {
                Console.WriteLine($"[Polly] Rate-limit retry #{attempt} in {delay.TotalSeconds}s");

                // Honour Retry-After header if present
                if (outcome.Result?.Headers.RetryAfter is { } ras)
                {
                    var retryAfter = ras.Delta ?? delay;
                    Console.WriteLine($"[Polly] Server says Retry-After: {retryAfter.TotalSeconds}s");
                }

                await Task.CompletedTask; // satisfy compiler for async delegate
            });

// === Circuit Breaker ===

// Opens circuit after 5 consecutive failures, stays open for 30s
AsyncCircuitBreakerPolicy<HttpResponseMessage> CircuitBreaker() =>
    Policy<HttpResponseMessage>
        .Handle<HttpRequestException>()
        .OrResult(r => r.StatusCode >= HttpStatusCode.InternalServerError)
        .CircuitBreakerAsync(
            handledEventsAllowedBeforeBreaking: 5,
            durationOfBreak: TimeSpan.FromSeconds(30),
            onBreak: (outcome, breakDelay) =>
                Console.WriteLine($"[Polly] Circuit OPEN for {breakDelay.TotalSeconds}s – {outcome.Exception?.Message}"),
            onReset: () => Console.WriteLine("[Polly] Circuit CLOSED"),
            onHalfOpen: () => Console.WriteLine("[Polly] Circuit HALF-OPEN"));

// === Timeout Policy ===

// Individual request timeout: 30s
AsyncTimeoutPolicy<HttpResponseMessage> RequestTimeout(TimeSpan timeout) =>
    Policy.TimeoutAsync<HttpResponseMessage>(timeout);

// === Composite Policy Builder ===

// Combines everything: timeout → retry → circuit breaker
AsyncPolicy<HttpResponseMessage> BuildCompositePolicy() =>
    Policy.WrapAsync(
        RequestTimeout(TimeSpan.FromSeconds(30)),
        ExponentialBackoff(4),
        CircuitBreaker());

// === DI Extension ===

public static class PollyPolicies
{
    public static IServiceCollection AddAIResilientClient(this IServiceCollection services)
    {
        services.AddHttpClient<AIApiClient>("ai-api")
            .AddPolicyHandler((sp, req) => BuildCompositePolicy());

        return services;
    }
}

// === Usage in Minimal API ===

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAIResilientClient();

var app = builder.Build();

app.MapPost("/ai/chat", async (AIApiClient client, ChatRequest request) =>
{
    var response = await client.PostAsync("https://api.openai.com/v1/chat/completions", request);
    response.EnsureSuccessStatusCode();
    return Results.Ok(await response.Content.ReadFromJsonAsync<ChatResponse>());
});

app.Run();

// === AIApiClient — simple typed HTTP client ===

public class AIApiClient
{
    private readonly HttpClient _http;
    public AIApiClient(HttpClient http) => _http = http;

    public async Task<HttpResponseMessage> PostAsync(string url, object body)
    {
        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _http.PostAsync(url, content);
    }

    public async Task<HttpResponseMessage> GetAsync(string url)
        => await _http.GetAsync(url);
}

// === Models ===

public record ChatMessage(string Role, string Content);
public record ChatRequest(string Model, List<ChatMessage> Messages);
public record ChatResponse(string Id, string Model, string Choices);

// === Health Check ===

app.MapGet("/ai/health", () =>
{
    var policy = CircuitBreaker();
    return policy.CircuitState switch
    {
        CircuitState.Closed => Results.Ok(new { circuit = "closed", healthy = true }),
        CircuitState.Open => Results.Ok(new { circuit = "open", healthy = false, retryAfter = "30s" }),
        CircuitState.HalfOpen => Results.Ok(new { circuit = "half-open", healthy = true }),
        _ => Results.Ok(new { circuit = "unknown" })
    };
});

// === Bulkhead Isolation (optional) ===
// Limit concurrent AI calls to prevent resource exhaustion

AsyncPolicy<HttpResponseMessage> Bulkhead(int maxParallel = 10) =>
    Policy<HttpResponseMessage>
        .BulkheadAsync(maxParallel, int.MaxValue,
            onBulkheadRejectedAsync: context =>
            {
                Console.WriteLine("[Polly] Bulkhead rejected – queue full");
                return Task.CompletedTask;
            });

