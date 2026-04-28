# .NET 10 AI API Quick-Start Cheatsheet
## Essential Commands, Patterns, and Quick Reference

*Part of the .NET 10 AI Developer Bundle — $47 Value*

---

# Installation & Setup

## .NET 10 SDK
```bash
# Check version
dotnet --version  # Should be 10.0.xxx

# If not installed, download from:
# https://dotnet.microsoft.com/download/dotnet/10.0
```

## Required Packages
```bash
dotnet add package Microsoft.SemanticKernel --version 2.0.0
dotnet add package Microsoft.SemanticKernel.AspNetCore --version 2.0.0
dotnet add package Microsoft.Extensions.AI --version 10.0.0
dotnet add package OpenTelemetry.Exporter.Console --version 1.9.0
```

## Environment Variables
```bash
export OPENAI_API_KEY=sk-your-key-here
export AZURE_OPENAI_ENDPOINT=https://your-resource.openai.azure.com/
export AZURE_OPENAI_KEY=your-azure-key
```

---

# Minimal API Pattern

## Basic Setup (Program.cs)
```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSemanticKernel(options => {
    options.DefaultModel = "gpt-4o-mini";
    options.ApiKey = builder.Configuration["OPENAI_API_KEY"];
});

var app = builder.Build();
```

## Single Endpoint
```csharp
app.MapPost("/api/generate", async (
    [FromBody] GenerateRequest request,
    [FromServices] ISemanticKernel kernel,
    CancellationToken ct) =>
{
    var chat = kernel.GetRequiredService<IChatCompletionService>();
    var result = await chat.GetTextMessageAsync(request.Prompt, cancellationToken: ct);
    return Results.Ok(new { text = result });
});

app.Run();
```

---

# Semantic Kernel DI

## Standard Registration
```csharp
builder.Services.AddSemanticKernel(options => {
    options.DefaultModel = "gpt-4o-mini";
    options.ApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
});
```

## Multi-Backend Registration
```csharp
services.AddKeyedSingleton<IChatCompletionService>("openai", (sp, _) => 
    new OpenAIChatCompletionService("gpt-4o-mini", apiKey));

services.AddKeyedSingleton<IChatCompletionService>("azure", (sp, _) => 
    new AzureOpenAIChatCompletionService(deployment, endpoint, apiKey));
```

## Kernel Creation
```csharp
var kernel = SemanticKernel.Create();
kernel.Plugins.AddFromType<WeatherPlugin>("Weather");
```

---

# Common Operations

## Text Generation
```csharp
var chat = kernel.GetRequiredService<IChatCompletionService>();
var result = await chat.GetTextMessageAsync(prompt, cancellationToken: ct);
```

## Streaming Generation
```csharp
var stream = chat.GetStreamingTextMessageAsync(prompt, cancellationToken: ct);
await foreach (var chunk in stream)
{
    Console.Write(chunk.Content);
}
```

## Chat with History
```csharp
var messages = new List<ChatMessage>
{
    new(AuthorRole.System, "You are helpful."),
    new(AuthorRole.User, "Hello"),
    new(AuthorRole.Assistant, "Hi! How can I help?"),
    new(AuthorRole.User, "What's the weather?")
};

var result = await chat.GetChatMessageAsync(messages, cancellationToken: ct);
```

## Embeddings
```csharp
var embedService = kernel.GetRequiredService<ITextEmbeddingGenerationService>();
var embedding = await embedService.GenerateEmbeddingAsync(text, cancellationToken: ct);
```

---

# RAG Pattern

## Query Flow
```csharp
// 1. Embed question
var queryVector = await embedService.GenerateEmbeddingAsync(question);

// 2. Search vector store
var results = await vectorStore.SearchAsync(new VectorSearchRequest
{
    QueryEmbedding = queryVector,
    Top = 5,
    SimilarityThreshold = 0.7
});

// 3. Build context
var context = string.Join("\n\n", results.Select(r => r.Content));

// 4. Generate with context
var prompt = $"Context:\n{context}\n\nQuestion: {question}";
var answer = await chat.GetTextMessageAsync(prompt);
```

---

# Tool Calling

## Plugin Definition
```csharp
public class MyPlugin
{
    [KernelFunction]
    [Description("Does something useful")]
    public async Task<string> DoSomething([Description("Input param")] string input)
    {
        return $"Result: {input}";
    }
}
```

## Registration & Invocation
```csharp
kernel.Plugins.AddFromType<MyPlugin>("MyPlugin");

var result = await kernel.Plugins["MyPlugin"].InvokeAsync(
    "DoSomething",
    new KernelArguments { ["input"] = "test" });
```

---

# Error Handling

## Exception Types
```csharp
try {
    var result = await chat.GetTextMessageAsync(prompt);
}
catch (RateLimitedException ex) {
    // Retry-After header handling
    context.Response.Headers.RetryAfter = ex.RetryAfter.TotalSeconds.ToString();
}
catch (TokenLimitExceededException ex) {
    // Reduce prompt size, truncate history
}
catch (AIException ex) {
    // Generic AI error handling
}
```

## Retry Policy
```csharp
var pipeline = new ResiliencePipelineBuilder<string>()
    .AddRetry(new RetryStrategyOptions<string>
    {
        MaxRetryAttempts = 3,
        Delay = TimeSpan.FromSeconds(2),
        BackoffType = DelayBackoffType.Exponential
    })
    .Build();
```

---

# Health Checks

## AI Health Check Registration
```csharp
builder.Services.AddHealthChecks()
    .AddCheck<AIHealthCheck>("ai_service", tags: new[] { "ai", "ready" });
```

## Custom Health Check
```csharp
public class AIHealthCheck : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken ct)
    {
        try {
            var chat = kernel.GetRequiredService<IChatCompletionService>();
            await chat.GetTextMessageAsync("ping", cancellationToken: ct);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) {
            return HealthCheckResult.Unhealthy("AI unreachable", exception: ex);
        }
    }
}
```

---

# Streaming Response

## SSE Endpoint
```csharp
app.MapPost("/api/chat/stream", async (
    HttpContext context,
    [FromBody] ChatRequest request,
    [FromServices] ISemanticKernel kernel) =>
{
    context.Response.ContentType = "text/event-stream";
    
    var chat = kernel.GetRequiredService<IChatCompletionService>();
    var stream = chat.GetStreamingTextMessageAsync(request.Prompt);
    
    await foreach (var chunk in stream)
    {
        await context.Response.WriteAsync($"data: {chunk.Content}\n\n");
        await context.Response.Body.FlushAsync();
    }
});
```

---

# Logging & Observability

## OpenTelemetry Setup
```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddAIInstrumentation()
        .AddConsoleExporter());
```

## Request Logging Middleware
```csharp
app.Use(async (context, next) =>
{
    var requestId = Guid.NewGuid().ToString();
    context.Items["RequestId"] = requestId;
    
    using var scope = logger.BeginScope(new { RequestId = requestId });
    
    var sw = Stopwatch.StartNew();
    await next();
    sw.Stop();
    
    logger.LogInformation("Request {Path} completed in {Elapsed}ms", 
        context.Request.Path, sw.ElapsedMilliseconds);
});
```

---

# Token Budgeting

## Estimation
```csharp
// Rough estimate: ~4 chars per token for English
int EstimateTokens(string text) => text.Length / 4;

// Check budget before API call
bool HasBudget(string prompt, string systemPrompt, int maxResponse) {
    var total = EstimateTokens(prompt) + EstimateTokens(systemPrompt) + maxResponse;
    return total <= 4096; // GPT-4 context window
}
```

## Truncation
```csharp
string TruncateToTokenLimit(string text, int maxTokens) {
    var maxChars = maxTokens * 4;
    if (text.Length <= maxChars) return text;
    return text[..maxChars] + "... [truncated]";
}
```

---

# Classification Pattern

## Simple Classification
```csharp
var categories = Enum.GetNames<TicketCategory>();
var prompt = $@"Classify: {text}\nCategories: {string.Join(", ", categories)}\nCategory:";

var result = await chat.GetTextMessageAsync(prompt);
var category = Enum.Parse<TicketCategory>(result.Trim(), ignoreCase: true);
```

---

# Configuration (appsettings.json)

```json
{
  "AI": {
    "Provider": "OpenAI",
    "DefaultModel": "gpt-4o-mini",
    "MaxTokens": 4000,
    "Temperature": 0.7,
    "TimeoutSeconds": 30
  },
  "VectorStore": {
    "Provider": "Qdrant",
    "Endpoint": "http://localhost:6333"
  }
}
```

---

# Common Models Reference

| Provider | Model | Use Case |
|----------|-------|----------|
| OpenAI | gpt-4o | Best overall, vision |
| OpenAI | gpt-4o-mini | Fast, cheap tasks |
| OpenAI | gpt-4-turbo | Long contexts |
| Azure OpenAI | gpt-4o | Enterprise, compliant |
| OpenAI | text-embedding-3-small | Fast embeddings |
| OpenAI | text-embedding-3-large | High quality embeddings |

---

# Package Quick Reference

```xml
<!-- Core AI -->
Microsoft.SemanticKernel (2.0.0+)
Microsoft.SemanticKernel.AspNetCore (2.0.0+)
Microsoft.Extensions.AI (10.0.0+)

<!-- Vector Stores -->
Microsoft.Extensions.AI.VectorStore.Qdrant (10.0.0+)
Microsoft.Extensions.AI.VectorStore.PgVector (10.0.0+)

<!-- Observability -->
OpenTelemetry.Exporter.Console (1.9.0+)
OpenTelemetry.Exporter.OpenTelemetryProtocol (1.9.0+)

<!-- Resilience -->
Microsoft.Extensions.Http.Resilience (10.0.0+)
```

---

# Performance Tips

1. **Stream for UX** — Use SSE streaming, perceived speed improves
2. **Cache embeddings** — Same text = same embedding, cache aggressively
3. **Set max_tokens** — Prevent runaway responses and costs
4. **Pool connections** — Use IHttpClientFactory
5. **Async all the way** — Never block on AI calls
6. **Batch when possible** — Multiple embeddings in one call

---

# Security Checklist

- [ ] API keys in environment variables, not code
- [ ] Input sanitization before AI calls
- [ ] Rate limiting per user/customer
- [ ] Request timeouts (30-60s max)
- [ ] Output validation on AI responses
- [ ] Audit logging for AI interactions
- [ ] Azure Key Vault or similar for enterprise

---

# Troubleshooting

## "API key not found"
```bash
export OPENAI_API_KEY=sk-...  # Linux/macOS
set OPENAI_API_KEY=sk-...     # Windows PowerShell
$env:OPENAI_API_KEY="sk-..."  # Windows CMD
```

## "Model not found"
- Verify model name matches provider exactly
- Check if model is available in your region/tier

## "Rate limit exceeded"
- Implement exponential backoff
- Add Retry-After header handling
- Consider upgrading tier or using alternative model

## "Request timeout"
- Reduce prompt length
- Truncate conversation history
- Set explicit timeout in AI options

---

# File Structure Template

```
src/
├── Api/
│   ├── Program.cs
│   ├── Endpoints/
│   │   ├── ChatEndpoint.cs
│   │   ├── EmbedEndpoint.cs
│   │   └── GenerateEndpoint.cs
│   └── Middleware/
│       └── AIRequestLoggingMiddleware.cs
├── Application/
│   ├── Services/
│   │   ├── RAGService.cs
│   │   ├── ClassificationService.cs
│   │   └── ResilientAIService.cs
│   └── Interfaces/
│       ├── IChatService.cs
│       └── IEmbeddingService.cs
├── Infrastructure/
│   ├── AI/
│   │   ├── OpenAIClientFactory.cs
│   │   └── AzureOpenAIClientFactory.cs
│   └── VectorStore/
│       └── QdrantVectorStoreFactory.cs
└── Common/
    ├── Models/
    └── Extensions/
```

---

# Next Steps

1. Run `dotnet new webapi` to create project
2. Add required packages
3. Set environment variables
4. Copy template from this cheatsheet
5. Test with a simple prompt
6. Add observability
7. Implement production patterns

---

*Quick reference v1.0 — .NET 10 / Semantic Kernel 2.0*

*See code-templates.md for 10 full templates and dotnet-10-ai-api-guide.md for detailed explanations.*
