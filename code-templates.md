# .NET 10 AI API Code Templates
## 10 Copy-Paste Templates for Common AI Integration Patterns

*Part of the .NET 10 AI Developer Bundle — 47 Value*

---

# Template 1: Minimal AI Endpoint

## When to Use
Single-purpose AI text generation endpoint with minimal setup.

## Prerequisites
```xml
<PackageReference Include="Microsoft.SemanticKernel.AspNetCore" Version="2.0.0" />
```

## Code

```csharp
// Program.cs or minimal API endpoint
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSemanticKernel(options => {
    options.DefaultModel = "gpt-4o-mini";
    options.ApiKey = builder.Configuration["OPENAI_API_KEY"];
});

var app = builder.Build();

app.MapPost("/api/generate", async (
    [FromBody] GenerateRequest request,
    [FromServices] ISemanticKernel kernel,
    CancellationToken ct) =>
{
    var chatService = kernel.GetRequiredService<IChatCompletionService>();
    var result = await chatService.GetTextMessageAsync(request.Prompt, cancellationToken: ct);
    return Results.Ok(new { text = result });
});

app.Run();

public record GenerateRequest(string Prompt);
```

## Customization Points
- Change model in `AddSemanticKernel` options
- Add temperature/maxTokens parameters
- Implement your own request validation

---

# Template 2: Chat Endpoint with History

## When to Use
Multi-turn conversation with context preservation.

## Code

```csharp
public class ChatEndpoint
{
    private readonly ISemanticKernel _kernel;
    private readonly ILogger<ChatEndpoint> _logger;

    public ChatEndpoint(ISemanticKernel kernel, ILogger<ChatEndpoint> logger)
    {
        _kernel = kernel;
        _logger = logger;
    }

    public async Task<IResult> HandleAsync(ChatRequest request, CancellationToken ct)
    {
        var chatService = _kernel.GetRequiredService<IChatCompletionService>();
        
        var messages = request.History.Select(m => new ChatMessage
        {
            Role = m.Role,
            Content = m.Content
        }).ToList();

        messages.Add(new ChatMessage { Role = AuthorRole.User, Content = request.Message });

        var result = await chatService.GetChatMessageAsync(messages, cancellationToken: ct);

        return Results.Ok(new ChatResponse
        {
            Message = result.Content,
            Role = "assistant"
        });
    }
}

public record ChatRequest(string Message, List<ChatMessage> History = null);
public record ChatMessage(string Role, string Content);
public record ChatResponse(string Message, string Role);
```

## Customization Points
- Store history in Redis/SQLite for persistence
- Implement history truncation at token limit
- Add typing indicators for UI

---

# Template 3: Streaming Response Endpoint

## When to Use
Real-time AI responses with Server-Sent Events for better perceived performance.

## Code

```csharp
public class StreamingChatEndpoint
{
    private readonly ISemanticKernel _kernel;

    public StreamingChatEndpoint(ISemanticKernel kernel)
    {
        _kernel = kernel;
    }

    public async Task StreamAsync(HttpContext context, ChatRequest request, CancellationToken ct)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.StatusCode = 200;

        var chatService = _kernel.GetRequiredService<IChatCompletionService>();
        var messages = request.History.Select(m => 
            new ChatMessage { Role = m.Role, Content = m.Content }).ToList();
        messages.Add(new ChatMessage { Role = AuthorRole.User, Content = request.Message });

        var stream = chatService.GetStreamingChatMessageAsync(messages, cancellationToken: ct);

        await foreach (var content in stream)
        {
            if (!string.IsNullOrEmpty(content.Content))
            {
                var data = JsonSerializer.Serialize(new { text = content.Content });
                await context.Response.WriteAsync($"data: {data}\n\n", ct);
                await context.Response.Body.FlushAsync(ct);
            }
        }

        await context.Response.WriteAsync("data: [DONE]\n\n", ct);
    }
}
```

## Frontend Consumption Example

```javascript
const response = await fetch('/api/chat/stream', {
    method: 'POST',
    body: JSON.stringify({ message: 'Hello', history: [] }),
    headers: { 'Content-Type': 'application/json' }
});

const reader = response.body.getReader();
const decoder = new TextDecoder();

while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    
    const text = decoder.decode(value);
    const lines = text.split('\n').filter(l => l.startsWith('data: '));
    
    for (const line of lines) {
        const data = JSON.parse(line.replace('data: ', ''));
        if (data.text) process.stdout.write(data.text);
    }
}
```

---

# Template 4: Semantic Kernel DI Registration

## When to Use
Proper dependency injection setup for Semantic Kernel with multiple backends.

## Code

```csharp
public static class SemanticKernelBuilderExtensions
{
    public static IServiceCollection AddAIServices(this IServiceCollection services, IConfiguration config)
    {
        // Primary OpenAI service
        services.AddSemanticKernel(options => {
            options.DefaultModel = config["AI:DefaultModel"] ?? "gpt-4o-mini";
            options.ApiKey = config["OPENAI_API_KEY"];
        });

        // Register by key for multi-backend scenarios
        services.AddKeyedSingleton<IChatCompletionService>("openai", (sp, _) => 
            new OpenAIChatCompletionService(
                config["AI:DefaultModel"],
                config["OPENAI_API_KEY"]));

        services.AddKeyedSingleton<IChatCompletionService>("azure", (sp, _) => 
            new AzureOpenAIChatCompletionService(
                config["AZURE_OPENAI_DEPLOYMENT"],
                config["AZURE_OPENAI_ENDPOINT"],
                config["AZURE_OPENAI_KEY"]));

        services.AddKeyedSingleton<ITextEmbeddingGenerationService>("openai-embed", (sp, _) => 
            new OpenAITextEmbeddingGenerationService("text-embedding-3-small", config["OPENAI_API_KEY"]));

        // Kernel factory
        services.AddSingleton<IKernelFactory, MultiBackendKernelFactory>();

        return services;
    }
}

public class MultiBackendKernelFactory : IKernelFactory
{
    public ISemanticKernel Create(string backend = "openai")
    {
        var kernel = SemanticKernel.Create();
        kernel.GetRequiredService<IChatCompletionService>()
            .Configure(backend);
        return kernel;
    }
}
```

---

# Template 5: RAG Query Pipeline

## When to Use
Retrieval Augmented Generation for Q&A over documents.

## Code

```csharp
public interface IRAGService
{
    Task<RAGResponse> QueryAsync(string question, CancellationToken ct = default);
}

public class RAGService : IRAGService
{
    private readonly IVectorStore _vectorStore;
    private readonly IChatCompletionService _chatService;
    private readonly ITextEmbeddingGenerationService _embeddingService;

    public RAGService(
        IVectorStore vectorStore,
        IChatCompletionService chatService,
        ITextEmbeddingGenerationService embeddingService)
    {
        _vectorStore = vectorStore;
        _chatService = chatService;
        _embeddingService = embeddingService;
    }

    public async Task<RAGResponse> QueryAsync(string question, CancellationToken ct = default)
    {
        // 1. Embed question
        var queryEmbedding = await _embeddingService.GenerateEmbeddingAsync(question, cancellationToken: ct);

        // 2. Retrieve context
        var searchResults = await _vectorStore.SearchAsync(
            new VectorSearchRequest
            {
                QueryEmbedding = queryEmbedding,
                Top = 5,
                SimilarityThreshold = 0.7
            },
            ct);

        // 3. Build prompt with context
        var context = string.Join("\n---\n", searchResults.Select(r => r.Content));
        var prompt = $@"Answer the question using only the provided context.

Context:
{context}

Question: {question}

Answer:";

        // 4. Generate response
        var response = await _chatService.GetTextMessageAsync(prompt, cancellationToken: ct);

        return new RAGResponse
        {
            Answer = response,
            Sources = searchResults.Select(r => new Source { Id = r.Id, Score = r.Score }).ToList()
        };
    }
}

public record RAGResponse(string Answer, List<Source> Sources);
public record Source(string Id, float Score);
```

---

# Template 6: AI Function/Tool Calling

## When to Use
Allowing AI to trigger actions (API calls, calculations, database queries).

## Code

```csharp
public class WeatherPlugin
{
    [KernelFunction]
    [Description("Get current weather conditions")]
    public async Task<string> GetWeather(
        [Description("City name")] string city)
    {
        // Simulated weather API call
        var conditions = new Dictionary<string, string>
        {
            ["Seattle"] = "Rainy, 58°F",
            ["Miami"] = "Sunny, 82°F",
            ["Denver"] = "Cloudy, 45°F"
        };

        return conditions.TryGetValue(city, out var weather)
            ? weather
            : "Weather data unavailable";
    }
}

public class ToolCallingEndpoint
{
    private readonly ISemanticKernel _kernel;

    public ToolCallingEndpoint(ISemanticKernel kernel)
    {
        _kernel = kernel;
        _kernel.Plugins.AddFromType<WeatherPlugin>("Weather");
    }

    public async Task<string> HandleAsync(string userMessage, CancellationToken ct)
    {
        var chatService = _kernel.GetRequiredService<IChatCompletionService>();

        var messages = new List<ChatMessage>
        {
            new(AuthorRole.System, "You are a helpful weather assistant. Use the getWeather function when users ask about weather."),
            new(AuthorRole.User, userMessage)
        };

        var result = await chatService.GetChatMessageAsync(messages, cancellationToken: ct);

        // Handle function calls in result
        if (result.ToolCalls?.Any() == true)
        {
            foreach (var toolCall in result.ToolCalls)
            {
                if (toolCall.FunctionName == "getWeather")
                {
                    var city = JsonSerializer.Deserialize<WeatherRequest>(toolCall.Arguments);
                    var weatherResult = await _kernel.Plugins["Weather"].InvokeAsync(
                        "GetWeather",
                        new KernelArguments { ["city"] = city.City },
                        ct);

                    // Continue conversation with result
                    messages.Add(result);
                    messages.Add(new ChatMessage(AuthorRole.Tool, weatherResult.ToString()));
                }
            }

            return await chatService.GetTextMessageAsync(messages, cancellationToken: ct);
        }

        return result.Content;
    }
}

public record WeatherRequest(string City);
```

---

# Template 7: Embedding Generation Service

## When to Use
Generating embeddings for search, similarity, or RAG implementations.

## Code

```csharp
public interface IEmbeddingService
{
    Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default);
    Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, CancellationToken ct = default);
}

public class OpenAIEmbeddingService : IEmbeddingService
{
    private readonly ITextEmbeddingGenerationService _inner;
    private readonly ILogger<OpenAIEmbeddingService> _logger;

    public OpenAIEmbeddingService(
        IOptions<OpenAIOptions> options,
        ILogger<OpenAIEmbeddingService> logger)
    {
        _inner = new OpenAITextEmbeddingGenerationService(
            "text-embedding-3-small",
            options.Value.ApiKey);
        _logger = logger;
    }

    public async Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default)
    {
        _logger.LogDebug("Generating embedding for {Length} characters", text.Length);
        
        var result = await _inner.GenerateEmbeddingAsync(text, cancellationToken: ct);
        return result.Vector.ToArray();
    }

    public async Task<List<float[]>> GenerateEmbeddingsAsync(
        IEnumerable<string> texts, 
        CancellationToken ct = default)
    {
        var results = new List<float[]>();
        
        foreach (var text in texts)
        {
            results.Add(await GenerateEmbeddingAsync(text, ct));
        }
        
        return results;
    }
}

// Usage in controller
public class EmbeddingController : ControllerBase
{
    private readonly IEmbeddingService _embeddingService;

    public EmbeddingController(IEmbeddingService embeddingService)
    {
        _embeddingService = embeddingService;
    }

    [HttpPost]
    public async Task<ActionResult<EmbeddingResponse>> Embed([FromBody] EmbedRequest request, CancellationToken ct)
    {
        var embedding = await _embeddingService.GenerateEmbeddingAsync(request.Text, ct);
        return Ok(new EmbeddingResponse(embedding));
    }
}

public record EmbedRequest(string Text);
public record EmbeddingResponse(float[] Embedding);
```

---

# Template 8: Classification Endpoint

## When to Use
Categorizing text into predefined classes using AI.

## Code

```csharp
public interface IClassificationService<T> where T : struct, Enum
{
    Task<T> ClassifyAsync(string text, CancellationToken ct = default);
    Task<ClassificationResult<T>> ClassifyWithConfidenceAsync(string text, CancellationToken ct = default);
}

public class OpenAIClassificationService<T> : IClassificationService<T> where T : struct, Enum
{
    private readonly IChatCompletionService _chatService;
    private readonly ILogger<OpenAIClassificationService<T>> _logger;

    public OpenAIClassificationService(
        IChatCompletionService chatService,
        ILogger<OpenAIClassificationService<T>> logger)
    {
        _chatService = chatService;
        _logger = logger;
    }

    public async Task<T> ClassifyAsync(string text, CancellationToken ct = default)
    {
        var enumValues = Enum.GetNames<T>();
        var prompt = $@"Classify the following text into exactly one category: {string.Join(", ", enumValues)}

Text: {text}
Category:";

        var result = await _chatService.GetTextMessageAsync(prompt, cancellationToken: ct);
        var categoryName = result.Trim();

        if (Enum.TryParse<T>(categoryName, ignoreCase: true, out var category))
        {
            return category;
        }

        _logger.LogWarning("Could not parse category '{Category}', defaulting to first enum value", categoryName);
        return Enum.GetValues<T>().First();
    }

    public async Task<ClassificationResult<T>> ClassifyWithConfidenceAsync(string text, CancellationToken ct = default)
    {
        // For production, consider using logprobs or structured outputs
        var category = await ClassifyAsync(text, ct);
        
        return new ClassificationResult<T>
        {
            Category = category,
            Confidence = 0.85f, // Placeholder - enable logprobs for real confidence
            Text = text
        };
    }
}

// Usage
public class TicketClassificationController : ControllerBase
{
    private readonly IClassificationService<TicketCategory> _classifier;

    public TicketClassificationController(IClassificationService<TicketCategory> classifier)
    {
        _classifier = classifier;
    }

    [HttpPost]
    public async Task<ActionResult<TicketCategory>> ClassifyTicket(
        [FromBody] TicketClassificationRequest request, 
        CancellationToken ct)
    {
        var category = await _classifier.ClassifyAsync(request.Description, ct);
        return Ok(category);
    }
}

public enum TicketCategory
{
    Billing,
    TechnicalSupport,
    Sales,
    GeneralInquiry,
    BugReport,
    FeatureRequest
}

public record TicketClassificationRequest(string Description);
public record ClassificationResult<T> where T : struct, Enum
{
    public T Category { get; init; }
    public float Confidence { get; init; }
    public string Text { get; init; }
}
```

---

# Template 9: AI Health Check

## When to Use
Production health checks for AI-integrated services.

## Code

```csharp
public class AIHealthCheck : IHealthCheck
{
    private readonly ISemanticKernel _kernel;
    private readonly ILogger<AIHealthCheck> _logger;

    public AIHealthCheck(ISemanticKernel kernel, ILogger<AIHealthCheck> logger)
    {
        _kernel = kernel;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var checkName = context.Registration.Name;

        try
        {
            // Test connectivity with minimal prompt
            var chatService = _kernel.GetRequiredService<IChatCompletionService>();
            var startTime = DateTime.UtcNow;
            
            var response = await chatService.GetTextMessageAsync(
                "ping",
                cancellationToken: cancellationToken);

            var latency = DateTime.UtcNow - startTime;

            return response.Contains("ping") || !string.IsNullOrEmpty(response)
                ? HealthCheckResult.Healthy($"AI service responding in {latency.TotalMilliseconds:F0}ms")
                : HealthCheckResult.Degraded("AI service returned unexpected response");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AI health check failed for {CheckName}", checkName);
            return HealthCheckResult.Unhealthy(
                "AI service unreachable",
                exception: ex,
                data: new Dictionary<string, object>
                {
                    ["CheckName"] = checkName,
                    ["Timestamp"] = DateTime.UtcNow
                });
        }
    }
}

// Registration
builder.Services.AddHealthChecks()
    .AddCheck<AIHealthCheck>("ai_service", tags: new[] { "ai", "ready" });
```

---

# Template 10: Retry Policy with Resilience Pipeline

## When to Use
Wrapping AI calls with automatic retry and circuit breaker for production resilience.

## Code

```csharp
public interface IResilientAIService
{
    Task<string> GenerateWithRetryAsync(string prompt, CancellationToken ct = default);
}

public class ResilientAIService : IResilientAIService
{
    private readonly IChatCompletionService _chatService;
    private readonly ResiliencePipeline<string> _pipeline;
    private readonly ILogger<ResilientAIService> _logger;

    public ResilientAIService(
        IChatCompletionService chatService,
        ILogger<ResilientAIService> logger)
    {
        _chatService = chatService;
        _logger = logger;

        _pipeline = new ResiliencePipelineBuilder<string>()
            .AddRetry(new RetryStrategyOptions<string>
            {
                ShouldHandle = new PredicateBuilder<string>()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>(ex => ex.InnerException is TimeoutException)
                    .HandleResult(r => string.IsNullOrEmpty(r)),
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    logger.LogWarning(
                        "Retry attempt {Attempt} after {Delay}s due to {Outcome}",
                        args.AttemptNumber,
                        args.RetryDelay.TotalSeconds,
                        args.Outcome.Exception?.Message ?? "empty result");
                    return ValueTask.CompletedTask;
                }
            })
            .AddTimeout(TimeSpan.FromSeconds(30))
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<string>
            {
                FailureRatio = 0.5,
                SamplingDuration = TimeSpan.FromSeconds(30),
                MinimumThroughput = 5,
                BreakDuration = TimeSpan.FromMinutes(1),
                OnOpened = args =>
                {
                    logger.LogError("Circuit breaker opened due to repeated failures");
                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    public async Task<string> GenerateWithRetryAsync(string prompt, CancellationToken ct = default)
    {
        return await _pipeline.ExecuteAsync(
            async token => await _chatService.GetTextMessageAsync(prompt, cancellationToken: token),
            ct);
    }
}

// Usage in DI
builder.Services.AddSingleton<IResilientAIService, ResilientAIService>();
```

---

# Quick Reference: Package Dependencies

```xml
<!-- Core -->
<PackageReference Include="Microsoft.SemanticKernel" Version="2.0.0" />
<PackageReference Include="Microsoft.SemanticKernel.AspNetCore" Version="2.0.0" />
<PackageReference Include="Microsoft.Extensions.AI" Version="10.0.0" />

<!-- Vector Stores -->
<PackageReference Include="Microsoft.Extensions.AI.VectorStore.Qdrant" Version="10.0.0" />

<!-- Observability -->
<PackageReference Include="OpenTelemetry.Exporter.Console" Version="1.9.0" />
<PackageReference Include="AspNetCore.HealthChecks.UI" Version="8.0.0" />

<!-- Resilience -->
<PackageReference Include="Microsoft.Extensions.Http.Resilience" Version="10.0.0" />
```

---

# Quick Reference: Environment Variables

```bash
# Required
OPENAI_API_KEY=sk-...

# Optional
AZURE_OPENAI_ENDPOINT=https://...
AZURE_OPENAI_KEY=...
AZURE_OPENAI_DEPLOYMENT=gpt-4o

# Vector Store
QDRANT_ENDPOINT=http://localhost:6333
QDRANT_API_KEY=...

# Observability
LOGFIRE_API_KEY=...
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317
```

---

*Templates v1.0 — Compatible with .NET 10 and Semantic Kernel 2.0*

*For the full guide with detailed explanations, see dotnet-10-ai-api-guide.md*
