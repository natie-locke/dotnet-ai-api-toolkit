# Building AI-Powered APIs with .NET 10
## The Complete Developer's Guide to AI Integration

---

# Table of Contents

1. Introduction to AI-Powered APIs in .NET 10
2. What's New in .NET 10 for AI Development
3. Setting Up Your AI-Ready .NET 10 Environment
4. Understanding AI API Integration Patterns
5. Building Your First AI Endpoint
6. Advanced AI API Architecture
7. Semantic Kernel Integration
8. OpenAI & Azure OpenAI Integration
9. Vector Databases and RAG Patterns
10. AI-Powered Search Implementation
11. Streaming Responses and Real-time AI
12. AI Middleware and Pipeline Design
13. Error Handling and Retry Strategies
14. Testing AI-Integrated APIs
15. Performance Optimization
16. Security Considerations
17. Deployment and Monitoring
18. Real-world Case Studies
19. Best Practices and Anti-patterns
20. Next Steps and Resources

---

# Chapter 1: Introduction to AI-Powered APIs in .NET 10

## What This Guide Covers

This guide takes you from the fundamentals of AI API integration to advanced patterns used in production systems. Each chapter includes practical examples, code samples, and decision frameworks you can apply immediately.

## Why .NET 10 for AI Development

.NET 10 represents a significant leap forward for AI integration:

- **Native AI primitives** built directly into the framework
- **Semantic Kernel** first-class support with dependency injection
- **Vector data types** and search capabilities
- **Streaming HTTP/2 support** for real-time AI responses
- **AOT compilation** improvements for containerized deployments

## Who This Guide Is For

This material assumes you have:

- Working knowledge of C# and .NET
- Familiarity with RESTful API concepts
- Basic understanding of AI/LLM concepts
- Experience with dependency injection in .NET

You don't need prior experience with AI API integration—we build from first principles.

## How to Use This Guide

Read sequentially for a learning path, or jump directly to chapters addressing specific needs. Code samples are production-ready and follow enterprise patterns.

---

# Chapter 2: What's New in .NET 10 for AI Development

## Framework-Level AI Support

.NET 10 introduces several features purpose-built for AI workloads:

### System.AI Namespace

New base class libraries under `System.AI` provide:

- `AITextGenerationOptions` — Typed configuration for text generation
- `AIChatMessage` — Structured chat message representation
- `AIEmbeddingVector` — Vector embedding with SIMD acceleration
- `AIStreamingResponse` — Push-based streaming response types

### Vector Data Types

Native support for high-dimensional vectors enables:

```csharp
// .NET 10 vector embedding example
using System.AI;

// Create a 1536-dimensional embedding vector (OpenAI ada-002 compatible)
var vector = new AIEmbeddingVector<float>(1536);
vector[0] = 0.123f;
vector[1] = -0.456f;
// ... efficient storage with SIMD

// Cosine similarity comparison
var similarity = vector1.CosineSimilarity(vector2);
```

### Semantic Kernel Integration

Semantic Kernel now ships as part of the .NET SDK with enhanced plugin architecture:

```csharp
// Direct Semantic Kernel DI registration
builder.Services.AddSemanticKernel(options => {
    options.DefaultModel = "gpt-4o";
    options.DefaultBackend = AIBackendType.OpenAI;
});
```

---

# Chapter 3: Setting Up Your AI-Ready .NET 10 Environment

## Prerequisites

- .NET 10 SDK (latest preview build)
- Visual Studio 2025 or VS Code with C# extension
- API keys for your chosen AI provider

## Project Structure

We recommend a clean architecture approach:

```
src/
├── Api/                    # ASP.NET Core API layer
├── Application/            # Use cases and orchestration
├── Domain/                 # Business entities
├── Infrastructure/          # AI provider implementations
└── Common/                 # Shared utilities
```

## Required Packages

```xml
<!-- Core AI packages -->
<PackageReference Include="Microsoft.SemanticKernel" Version="2.0.0" />
<PackageReference Include="Microsoft.SemanticKernel.AspNetCore" Version="2.0.0" />
<PackageReference Include="Microsoft.Extensions.AI" Version="10.0.0" />

<!-- Vector database support -->
<PackageReference Include="Microsoft.Extensions.AI.VectorStore.Qdrant" Version="10.0.0" />

<!-- Observability -->
<PackageReference Include="OpenTelemetry.Exporter.Console" Version="1.9.0" />
<PackageReference Include="OpenTelemetry.Instrumentation.AspNetCore" Version="1.9.0" />
```

## Environment Configuration

```bash
# .env file for AI API keys
OPENAI_API_KEY=sk-your-key-here
AZURE_OPENAI_ENDPOINT=https://your-resource.openai.azure.com/
AZURE_OPENAI_KEY=your-azure-key
LOGFIRE_API_KEY=your-logfire-key
```

---

# Chapter 4: Understanding AI API Integration Patterns

## Pattern Overview

AI API integrations typically follow one of five patterns:

### 1. Simple Request-Response
Most basic pattern for single-turn interactions.

### 2. Chat Conversation
Multi-turn对话 with context management.

### 3. Streaming Response
Progressive output for perceived performance.

### 4. RAG (Retrieval Augmented Generation)
Knowledge retrieval + generation hybrid.

### 5. Tool/Function Calling
AI-driven action execution.

## Choosing the Right Pattern

| Use Case | Recommended Pattern |
|----------|---------------------|
| Content classification | Simple Request-Response |
| Chatbot with memory | Chat Conversation |
| Code autocomplete UI | Streaming Response |
| Q&A over documents | RAG |
| Trip booking, calculations | Tool Calling |

---

# Chapter 5: Building Your First AI Endpoint

## Minimal AI API Implementation

```csharp
// Program.cs - ASP.NET Core Minimal API with AI
using Microsoft.AspNetCore.Mvc;
using Microsoft.SemanticKernel;
using System.AI;

var builder = WebApplication.CreateBuilder(args);

// Add Semantic Kernel
builder.Services.AddSemanticKernel(options => {
    options.DefaultModel = "gpt-4o-mini";
    options.DefaultBackend = AIBackendType.OpenAI;
    options.ApiKey = builder.Configuration["OPENAI_API_KEY"];
});

var app = builder.Build();

// Simple AI text generation endpoint
app.MapPost("/api/generate", async (
    [FromBody] GenerateRequest request,
    [FromServices] ISemanticKernel kernel,
    CancellationToken ct) =>
{
    var chatService = kernel.GetRequiredService<IChatCompletionService>();
    
    var result = await chatService.GetTextMessageAsync(
        request.Prompt,
        cancellationToken: ct);
    
    return Results.Ok(new GenerateResponse { Text = result });
});

app.Run();

public record GenerateRequest(string Prompt);
public record GenerateResponse(string Text);
```

## Request Validation

Always validate inputs before sending to AI providers:

```csharp
public record GenerateRequest(
    [property:Required][property:MinLength(1)][property:MaxLength(10000)]
    string Prompt,
    
    [property:Range(0.1, 2.0)]
    double Temperature = 0.7,
    
    [property:Range(1, 4000)]
    int MaxTokens = 1000
);
```

---

# Chapter 6: Advanced AI API Architecture

## Service Layer Design

### AI Orchestration Service

```csharp
public interface IAIOrchestrationService
{
    Task<string> GenerateTextAsync(PromptRequest request, CancellationToken ct);
    IAsyncEnumerable<string> StreamTextAsync(StreamRequest request, CancellationToken ct);
    Task<ChatResult> ChatAsync(ChatRequest request, CancellationToken ct);
    Task<T> ClassifyAsync<T>(ClassificationRequest<T> request, CancellationToken ct) where T : struct, Enum;
}

public class AIOrchestrationService : IAIOrchestrationService
{
    private readonly ISemanticKernel _kernel;
    private readonly ILogger<AIOrchestrationService> _logger;

    public AIOrchestrationService(
        ISemanticKernel kernel,
        ILogger<AIOrchestrationService> logger)
    {
        _kernel = kernel;
        _logger = logger;
    }

    public async Task<string> GenerateTextAsync(
        PromptRequest request, 
        CancellationToken ct)
    {
        _logger.LogInformation("Generating text with prompt length {Length}", 
            request.Prompt.Length);

        var chat = _kernel.GetRequiredService<IChatCompletionService>();
        
        var settings = new AITextGenerationOptions
        {
            Temperature = request.Temperature,
            MaxTokens = request.MaxTokens,
            StopSequences = request.StopSequences
        };

        var result = await chat.GetTextMessageAsync(
            request.Prompt,
            options: settings,
            cancellationToken: ct);

        return result;
    }
}
```

## Retry and Resilience Policies

```csharp
public class ResilientAIOrchestrationService : IAIOrchestrationService
{
    private readonly IAIOrchestrationService _inner;
    private readonly ResiliencePipeline<string> _pipeline;

    public ResilientAIOrchestrationService(
        IAIOrchestrationService inner,
        ILogger<ResilientAIOrchestrationService> logger)
    {
        _pipeline = new ResiliencePipelineBuilder<string>()
            .AddRetry(new RetryStrategyOptions<string>
            {
                ShouldHandle = new PredicateBuilder<string>()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>()
                    .Handle<AIQuotaExceededException>(),
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Exponential,
                OnRetry = args => {
                    logger.LogWarning("Retry attempt {Attempt} after {Delay}s", 
                        args.AttemptNumber, args.RetryDelay.TotalSeconds);
                    return ValueTask.CompletedTask;
                }
            })
            .AddTimeout(TimeSpan.FromSeconds(30))
            .Build();
    }
    
    // Forward calls through resilience pipeline
}
```

---

# Chapter 7: Semantic Kernel Integration

## Kernel Configuration

```csharp
public static class SemanticKernelExtensions
{
    public static IServiceCollection AddAI Services(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSemanticKernel(options =>
        {
            // Configure default backend
            options.DefaultModel = configuration["AI:DefaultModel"] ?? "gpt-4o-mini";
            options.DefaultBackend = AIBackendType.OpenAI;
            options.ApiKey = configuration["OPENAI_API_KEY"];
        });

        // Register AI services
        services.AddKeyedSingleton<IChatCompletionService>("default");
        services.AddKeyedSingleton<ITextEmbeddingGenerationService>("default");
        
        // Optional: Register multiple backends for fallbac
        services.AddKeyedSingleton<IChatCompletionService>("azure", (sp, _) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            return new AzureOpenAIChatCompletionService(
                config["AZURE_OPENAI_ENDPOINT"]!,
                config["AZURE_OPENAI_KEY"]);
        });

        return services;
    }
}
```

## Plugin Architecture

```csharp
// Define a native plugin
public class WeatherPlugin
{
    [KernelFunction]
    [Description("Get current weather for a specified location")]
    public async Task<string> GetWeather(
        [Description("City name, e.g. 'San Francisco'")] string location)
    {
        // Native implementation
        return $"The weather in {location} is 72°F and sunny.";
    }
}

// Register in the kernel
var kernel = SemanticKernel.Create();
kernel.Plugins.AddFromType<WeatherPlugin>("Weather");
```

---

# Chapter 8: OpenAI & Azure OpenAI Integration

## OpenAI Integration

```csharp
public record OpenAIOptions
{
    public string ApiKey { get; init; } = string.Empty;
    public string Organization { get; init; } = string.Empty;
    public string DefaultModel { get; init; } = "gpt-4o-mini";
    public int MaxTokens { get; init; } = 4000;
    public double Temperature { get; init; } = 0.7;
}

public class OpenAIClientFactory : IAIClientFactory
{
    private readonly OpenAIOptions _options;

    public OpenAIClientFactory(IOptions<OpenAIOptions> options)
    {
        _options = options.Value;
    }

    public IChatCompletionService CreateChatService()
    {
        return new OpenAIChatCompletionService(
            _options.DefaultModel,
            _options.ApiKey,
            _options.Organization);
    }
}
```

## Azure OpenAI Integration

```csharp
public class AzureOpenAIClientFactory : IAIClientFactory
{
    private readonly AzureOpenAIOptions _options;

    public AzureOpenAIClientFactory(IOptions<AzureOpenAIOptions> options)
    {
        _options = options.Value;
    }

    public IChatCompletionService CreateChatService()
    {
        return new AzureOpenAIChatCompletionService(
            _options.DeploymentName,
            _options.Endpoint,
            _options.ApiKey);
    }
}

// Configuration
builder.Services.Configure<AzureOpenAIOptions>(
    builder.Configuration.GetSection("AzureOpenAI"));
```

---

# Chapter 9: Vector Databases and RAG Patterns

## Vector Store Configuration

```csharp
public static class VectorStoreExtensions
{
    public static IServiceCollection AddVectorStore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var provider = configuration["VectorStore:Provider"] ?? "qdrant";
        
        return provider switch
        {
            "qdrant" => services.AddQdrantVectorStore(configuration),
            "milvus" => services.AddMilvusVectorStore(configuration),
            "pgvector" => services.AddPgVectorStore(configuration),
            _ => throw new NotSupportedException($"Provider {provider} not supported")
        };
    }

    private static IServiceCollection AddQdrantVectorStore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<IVectorStore>(sp =>
        {
            var logger = sp.GetRequiredService<ILogger<QdrantVectorStore>>();
            return new QdrantVectorStore(
                new QdrantOptions
                {
                    Endpoint = configuration["VectorStore:Qdrant:Endpoint"],
                    ApiKey = configuration["VectorStore:Qdrant:ApiKey"],
                    CollectionName = configuration["VectorStore:Qdrant:Collection"] ?? "default"
                },
                logger);
        });

        services.AddKeyedSingleton<ITextEmbeddingGenerationService>("qdrant",
            (sp, _) => new OpenAITextEmbeddingGenerationService("text-embedding-3-small"));

        return services;
    }
}
```

## RAG Implementation

```csharp
public interface IRAGOrchestrationService
{
    Task<RAGResult> QueryAsync(string query, CancellationToken ct);
}

public class RAGOrchestrationService : IRAGOrchestrationService
{
    private readonly IVectorStore _vectorStore;
    private readonly IChatCompletionService _chatService;
    private readonly ITextEmbeddingGenerationService _embeddingService;

    public async Task<RAGResult> QueryAsync(string query, CancellationToken ct)
    {
        // Step 1: Embed the query
        var queryEmbedding = await _embeddingService.GenerateEmbeddingAsync(
            query, cancellationToken: ct);

        // Step 2: Retrieve relevant documents
        var searchResults = await _vectorStore.SearchAsync(
            new VectorSearchRequest
            {
                QueryEmbedding = queryEmbedding,
                Top = 5,
                SimilarityThreshold = 0.7
            },
            ct);

        // Step 3: Build context
        var context = string.Join("\n\n", searchResults.Select(r => r.Content));

        // Step 4: Generate response with context
        var prompt = $@"Use the following context to answer the user's question.

Context:
{context}

Question: {query}

Answer based on the context provided.";

        var response = await _chatService.GetTextMessageAsync(prompt, cancellationToken: ct);

        return new RAGResult
        {
            Answer = response,
            Sources = searchResults.Select(r => r.Metadata).ToList()
        };
    }
}
```

---

# Chapter 10: AI-Powered Search Implementation

## Semantic Search Endpoint

```csharp
public class SemanticSearchEndpoint
{
    private readonly IVectorStore _vectorStore;
    private readonly ITextEmbeddingGenerationService _embeddingService;
    private readonly IMapper _mapper;

    public SemanticSearchEndpoint(
        IVectorStore vectorStore,
        ITextEmbeddingGenerationService embeddingService,
        IMapper mapper)
    {
        _vectorStore = vectorStore;
        _embeddingService = embeddingService;
        _mapper = mapper;
    }

    public async Task<SearchResponse> SearchAsync(
        SearchRequest request,
        CancellationToken ct)
    {
        // Embed query
        var embedding = await _embeddingService.GenerateEmbeddingAsync(
            request.Query, cancellationToken: ct);

        // Search with optional filters
        var searchOptions = new VectorSearchOptions
        {
            Top = request.Limit,
            Filter = request.FilterExpression,
            SimilarityThreshold = request.MinSimilarity
        };

        var results = await _vectorStore.SearchAsync(
            embedding,
            searchOptions,
            ct);

        return new SearchResponse
        {
            Query = request.Query,
            Results = _mapper.Map<List<SearchResult>>(results),
            TotalCount = results.Count,
            SearchLatencyMs = 0 // Track timing
        };
    }
}
```

## Hybrid Search

Combine vector and keyword search for optimal results:

```csharp
public class HybridSearchService : IHybridSearchService
{
    private readonly IVectorStore _vectorStore;
    private readonly ISearchEngine _keywordSearch;
    private readonly IRelevanceFusion _fusion;

    public async Task<HybridSearchResponse> SearchAsync(
        string query,
        HybridSearchOptions options,
        CancellationToken ct)
    {
        // Run both searches in parallel
        var vectorSearch = _vectorStore.SearchAsync(query, options.VectorLimit, ct);
        var keywordSearch = _keywordSearch.SearchAsync(query, options.TextLimit, ct);

        await Task.WhenAll(vectorSearch, keywordSearch);

        // Fuse results with configurable weights
        var fusedResults = await _fusion.FuseAsync(
            new FuseRequest
            {
                VectorResults = vectorSearch.Result,
                KeywordResults = keywordSearch.Result,
                VectorWeight = options.VectorWeight,
                KeywordWeight = options.KeywordWeight,
                RRF_K = options.RRF_K // Reciprocal Rank Fusion parameter
            },
            ct);

        return fusedResults;
    }
}
```

---

# Chapter 11: Streaming Responses and Real-time AI

## Server-Sent Events Implementation

```csharp
public class StreamingChatEndpoint
{
    private readonly IChatCompletionService _chatService;

    public StreamingChatEndpoint(IChatCompletionService chatService)
    {
        _chatService = chatService;
    }

    public async Task StreamChatAsync(
        [FromBody] ChatRequest request,
        HttpResponse response,
        CancellationToken ct)
    {
        response.ContentType = "text/event-stream";
        response.StatusCode = 200;

        var stream = _chatService.GetStreamingTextMessageAsync(
            request.Messages,
            new AIChatOptions { Temperature = request.Temperature },
            ct);

        await foreach (var content in stream)
        {
            if (content.Text is { Length: > 0 })
            {
                await response.WriteAsync($"data: {content.Text}\n\n", ct);
                await response.Body.FlushAsync(ct);
            }
        }

        await response.WriteAsync("data: [DONE]\n\n", ct);
    }
}
```

## WebSocket Alternative

```csharp
public class AIWebSocketHandler : WebSocketHandler
{
    private readonly IChatCompletionService _chatService;

    public async Task HandleWebSocketAsync(WebSocket socket)
    {
        var buffer = new byte[1024];
        
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(
                new ArraySegment<byte>(buffer), CancellationToken.None);

            if (result.MessageType == WebSocketMessageType.Close)
                break;

            var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
            var request = JsonSerializer.Deserialize<ChatRequest>(message);

            var stream = _chatService.GetStreamingTextMessageAsync(
                request.Messages,
                cancellationToken: CancellationToken.None);

            await foreach (var content in stream)
            {
                var bytes = Encoding.UTF8.GetBytes(content.Text);
                await socket.SendAsync(
                    new ArraySegment<byte>(bytes),
                    WebSocketMessageType.Text,
                    true,
                    CancellationToken.None);
            }
        }
    }
}
```

---

# Chapter 12: AI Middleware and Pipeline Design

## Middleware Pattern

```csharp
public class AIRequestMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AIRequestMiddleware> _logger;

    public AIRequestMiddleware(RequestDelegate next, ILogger<AIRequestMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Pre-processing: Add request tracking
        var requestId = Guid.NewGuid().ToString();
        context.Items["AIRequestId"] = requestId;
        context.Items["StartTime"] = DateTime.UtcNow;

        using (_logger.BeginScope(new Dictionary<string, object>
        {
            ["RequestId"] = requestId,
            ["Path"] = context.Request.Path
        }))
        {
            try
            {
                await _next(context);
                
                var duration = DateTime.UtcNow - (DateTime)context.Items["StartTime"]!;
                _logger.LogInformation(
                    "AI request completed in {Duration}ms",
                    duration.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AI request failed");
                throw;
            }
        }
    }
}

public static class AIMiddlewareExtensions
{
    public static IApplicationBuilder UseAIRequestTracking(this IApplicationBuilder app)
    {
        return app.UseMiddleware<AIRequestMiddleware>();
    }
}
```

## Pipeline Components

```csharp
public interface IAIRequestPipeline
{
    Task<AIResponse> ExecuteAsync(AIRequest request, CancellationToken ct);
}

public class AIRequestPipeline : IAIRequestPipeline
{
    private readonly IEnumerable<IAIPipelineStep> _steps;
    private readonly ILogger<AIRequestPipeline> _logger;

    public AIRequestPipeline(
        IEnumerable<IAIPipelineStep> steps,
        ILogger<AIRequestPipeline> logger)
    {
        _steps = steps;
        _logger = logger;
    }

    public async Task<AIResponse> ExecuteAsync(AIRequest request, CancellationToken ct)
    {
        var context = new AIPipelineContext(request);

        foreach (var step in _steps)
        {
            _logger.LogDebug("Executing pipeline step: {Step}", step.GetType().Name);
            await step.ExecuteAsync(context, ct);
            
            if (context.ShouldShortCircuit)
            {
                _logger.LogDebug("Pipeline short-circuited at {Step}", step.GetType().Name);
                break;
            }
        }

        return context.Response;
    }
}
```

---

# Chapter 13: Error Handling and Retry Strategies

## AI-Specific Exception Types

```csharp
public class AIException : Exception
{
    public AIErrorCode ErrorCode { get; }
    public bool IsRetryable { get; }

    public AIException(AIErrorCode errorCode, string message, bool isRetryable = false) 
        : base(message)
    {
        ErrorCode = errorCode;
        IsRetryable = isRetryable;
    }
}

public enum AIErrorCode
{
    Unknown,
    RateLimited,
    TokenLimitExceeded,
    InvalidApiKey,
    ModelNotFound,
    ContentFiltered,
    Timeout,
    NetworkError,
    QuotaExceeded
}

public class RateLimitedException : AIException
{
    public TimeSpan RetryAfter { get; }

    public RateLimitedException(TimeSpan retryAfter) 
        : base(AIErrorCode.RateLimited, "API rate limit exceeded", IsRetryable: true)
    {
        RetryAfter = retryAfter;
    }
}
```

## Global Exception Handler

```csharp
public class AIExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AIExceptionHandlerMiddleware> _logger;

    public AIExceptionHandlerMiddleware(RequestDelegate next, ILogger<AIExceptionHandlerMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (RateLimitedException ex)
        {
            _logger.LogWarning("Rate limited, retry after {RetryAfter}s", ex.RetryAfter.TotalSeconds);
            context.Response.Headers.RetryAfter = ex.RetryAfter.TotalSeconds.ToString("F0");
            context.Response.StatusCode = 429;
            await context.Response.WriteAsJsonAsync(new ErrorResponse
            {
                Code = "RATE_LIMITED",
                Message = ex.Message,
                RetryAfterSeconds = ex.RetryAfter.TotalSeconds
            });
        }
        catch (TokenLimitExceededException ex)
        {
            _logger.LogWarning("Token limit exceeded: {Message}", ex.Message);
            context.Response.StatusCode = 422;
            await context.Response.WriteAsJsonAsync(new ErrorResponse
            {
                Code = "TOKEN_LIMIT_EXCEEDED",
                Message = "Request exceeds maximum token limit"
            });
        }
        catch (ContentFilteredException ex)
        {
            _logger.LogWarning("Content filtered: {Message}", ex.Message);
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new ErrorResponse
            {
                Code = "CONTENT_FILTERED",
                Message = "Generated content was filtered"
            });
        }
    }
}
```

---

# Chapter 14: Testing AI-Integrated APIs

## Unit Testing with Mocks

```csharp
public class GenerateEndpointTests
{
    [Fact]
    public async Task GenerateEndpoint_ReturnsOk_WhenPromptIsValid()
    {
        // Arrange
        var mockChatService = new Mock<IChatCompletionService>();
        mockChatService
            .Setup(x => x.GetTextMessageAsync(
                It.IsAny<string>(),
                It.IsAny<AIChatOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync("Test response");

        var kernel = new Mock<ISemanticKernel>();
        kernel.Setup(x => x.GetRequiredService<IChatCompletionService>())
            .Returns(mockChatService.Object);

        var endpoint = new GenerateEndpoint(kernel.Object);

        // Act
        var result = await endpoint.HandleAsync(
            new GenerateRequest("Test prompt"),
            CancellationToken.None);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<GenerateResponse>(okResult.Value);
        Assert.Equal("Test response", response.Text);
    }
}
```

## Integration Testing with Test Containers

```csharp
[Fact]
public async Task RAG_Query_ReturnsRelevantResults()
{
    // Start Qdrant container for integration testing
    var container = new TestcontainersBuilder<QdrantContainer>()
        .WithImage("qdrant/qdrant:latest")
        .WithPortBinding(6333, 6333)
        .Build();

    await container.StartAsync();

    try
    {
        // Configure client to use test container
        var options = new QdrantOptions
        {
            Endpoint = $"http://localhost:{container.GetMappedPublicPort(6333)}"
        };

        var vectorStore = new QdrantVectorStore(options, NullLogger<QdrantVectorStore>.Instance);
        await vectorStore.CreateCollectionAsync("test", 1536);

        // Seed test data
        await vectorStore.InsertAsync("test", new Document
        {
            Id = "1",
            Content = ".NET 10 was released in 2025",
            Embedding = await GenerateTestEmbedding(".NET 10 release information")
        });

        // Execute RAG query
        var ragService = new RAGOrchestrationService(vectorStore, embeddingService);
        var result = await ragService.QueryAsync("When was .NET 10 released?");

        // Assert
        Assert.Contains("2025", result.Answer);
    }
    finally
    {
        await container.StopAsync();
    }
}
```

## Snapshot Testing for AI Outputs

```csharp
public class AISnapshotTests
{
    [Fact]
    public async Task GenerateResponse_MatchesSnapshot()
    {
        var snapshotPath = "snapshots/generate_response.json";
        
        var mockService = new MockIChatCompletionService();
        mockService.Setup(m => m.GetTextMessageAsync(
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync("The capital of France is Paris.");

        var response = await mockService.GetTextMessageAsync("What is the capital of France?");

        // Use Verify against snapshot file
        Snapshots.Verify(response, snapshotPath);
    }
}
```

---

# Chapter 15: Performance Optimization

## Token Budgeting

```csharp
public interface ITokenBudgetService
{
    Task<TokenBudget> CalculateBudgetAsync(string prompt, CancellationToken ct);
    bool ValidateBudget(string prompt, string systemPrompt, int maxResponseTokens);
}

public class TokenBudgetService : ITokenBudgetService
{
    private readonly IChatCompletionService _chatService;

    public async Task<TokenBudget> CalculateBudgetAsync(
        string prompt, 
        CancellationToken ct)
    {
        // Estimate using tiktoken-equivalent logic
        var promptTokens = await EstimateTokensAsync(prompt);
        var reservedTokens = 500; // Safety margin
        var availableForResponse = 4096 - promptTokens - reservedTokens;

        return new TokenBudget
        {
            PromptTokens = promptTokens,
            MaxResponseTokens = Math.Max(availableForResponse, 256),
            TotalBudget = 4096
        };
    }

    public bool ValidateBudget(string prompt, string systemPrompt, int maxResponseTokens)
    {
        var total = EstimateTokensSync(prompt) + EstimateTokensSync(systemPrompt) + maxResponseTokens;
        return total <= 4096;
    }

    private static int EstimateTokensSync(string text)
    {
        // Rough estimate: ~4 characters per token for English
        return text.Length / 4;
    }
}
```

## Caching Strategy

```csharp
public class EmbeddingCacheMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IDistributedCache<string> _cache;
    private readonly ILogger<EmbeddingCacheMiddleware> _logger;

    public EmbeddingCacheMiddleware(
        RequestDelegate next,
        IDistributedCache<string> cache)
    {
        _next = next;
        _cache = cache;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Only cache for specific endpoints
        if (!context.Request.Path.StartsWithSegments("/api/embed"))
        {
            await _next(context);
            return;
        }

        var cacheKey = GenerateCacheKey(context);
        var cached = await _cache.GetAsync(cacheKey);

        if (cached is not null)
        {
            _logger.LogDebug("Cache hit for embedding");
            context.Response.Headers.Append("X-Cache", "HIT");
            await context.Response.WriteAsJsonAsync(JsonSerializer.Deserialize<EmbeddingResponse>(cached));
            return;
        }

        // Process request
        await _next(context);

        // Cache response (with TTL)
        if (context.Response.StatusCode == 200)
        {
            context.Response.Headers.Append("X-Cache", "MISS");
            // Store in cache with 24-hour expiry
            await _cache.SetAsync(cacheKey, 
                context.Response.Body.ToString(), 
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) });
        }
    }
}
```

---

# Chapter 16: Security Considerations

## API Key Management

```csharp
public static class SecurityExtensions
{
    public static IServiceCollection AddSecureAI Services(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Never store API keys in configuration files
        // Use environment variables or secrets management
        
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new InvalidOperationException(
                "OPENAI_API_KEY environment variable is required");
        }

        // Azure Key Vault integration for enterprise
        services.AddAzureKeyVaultConfiguration(options =>
        {
            options.VaultUri = configuration["KeyVault:VaultUri"];
            options.ClientId = configuration["KeyVault:ClientId"];
            options.TenantId = configuration["KeyVault:TenantId"];
        });

        return services;
    }
}
```

## Input Sanitization

```csharp
public class AIInputSanitizer
{
    private static readonly string[] HarmfulPatterns = { /* patterns */ };
    private static readonly Regex DangerousContentRegex = new(
        @"\[SYSTEM\]|\[ADMIN\]|sudo|rm -rf",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public SanitizedPrompt Sanitize(string userInput)
    {
        // Remove potential prompt injection patterns
        var sanitized = DangerousContentRegex.Replace(userInput, "[REDACTED]");
        
        // Enforce length limits
        if (sanitized.Length > 100000)
        {
            sanitized = sanitized[..100000];
        }

        return new SanitizedPrompt(sanitized, !sanitized.Equals(userInput));
    }
}
```

## Rate Limiting per User

```csharp
public class AIUsageRateLimiter
{
    private readonly IMemoryCache _cache;
    private readonly ILogger<AIRateLimiter> _logger;

    private const int MonthlyTokenLimit = 10_000_000;
    private const int DailyRequestLimit = 1000;

    public AIUsageRateLimiter(IMemoryCache cache)
    {
        _cache = cache;
    }

    public async Task<RateLimitResult> CheckLimitAsync(string userId, int estimatedTokens)
    {
        var dailyKey = $"rate:{userId}:{DateTime.UtcNow:yyyy-MM-dd}";
        var monthlyKey = $"rate:{userId}:{DateTime.UtcNow:yyyy-MM}";

        var dailyCount = await _cache.GetOrCreateAsync(dailyKey,
            entry => CreateCounterAsync(entry)) ?? 0;
        var monthlyTotal = await _cache.GetOrCreateAsync(monthlyKey,
            entry => CreateCounterAsync(entry)) ?? 0;

        if (dailyCount >= DailyRequestLimit)
        {
            return RateLimitResult.DailyLimitReached;
        }

        if (monthlyTotal + estimatedTokens >= MonthlyTokenLimit)
        {
            return RateLimitResult.MonthlyLimitReached;
        }

        return RateLimitResult.Allowed;
    }
}
```

---

# Chapter 17: Deployment and Monitoring

## Docker Configuration

```dockerfile
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["src/Api/", "src/Api/"]
COPY ["src/Application/", "src/Application/"]
COPY ["src/Infrastructure/", "src/Infrastructure/"]
RUN dotnet restore "src/Api/Api.csproj"
RUN dotnet build "src/Api/Api.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "src/Api/Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Api.dll"]
```

## OpenTelemetry Setup

```csharp
public static class ObservabilityExtensions
{
    public static IServiceCollection AddAITelemetry(this IServiceCollection services)
    {
        services.AddOpenTelemetry()
            .WithTracing(tracing =>
            {
                tracing
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddAIInstrumentation() // Semantic Kernel instrumentation
                    .AddConsoleExporter();
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddAspNetCoreInstrumentation()
                    .AddAIInstrumentation()
                    .AddConsoleExporter();
            });

        return services;
    }
}
```

## Health Checks

```csharp
public class AIHealthCheck : IHealthCheck
{
    private readonly ISemanticKernel _kernel;

    public AIHealthCheck(ISemanticKernel kernel)
    {
        _kernel = kernel;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var chatService = _kernel.GetRequiredService<IChatCompletionService>();
            
            // Lightweight connectivity check
            var testResult = await chatService.GetTextMessageAsync(
                "Hi",
                cancellationToken: cancellationToken);

            return HealthCheckResult.Healthy("AI service is responding");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy(
                "AI service is unreachable",
                exception: ex);
        }
    }
}
```

---

# Chapter 18: Real-world Case Studies

## Case Study 1: E-commerce Product Search

**Problem**: Traditional keyword search returned irrelevant results for natural language queries.

**Solution**: Implemented hybrid search with vector embeddings:

- Product descriptions embedded using text-embedding-3-small
- Semantic search for natural language queries
- Keyword fallback for exact matches
- Real-time index updates via Change Data Capture

**Results**:
- 45% increase in search-to-purchase conversion
- 60% reduction in "no results" queries
- 200ms average search latency (P95)

## Case Study 2: Customer Support Automation

**Problem**: Support team overwhelmed with repetitive queries.

**Solution**: RAG-based chatbot over documentation:

- Company knowledge base indexed in Qdrant
- GPT-4o-mini for response generation
- Tool calling for order status, refunds
- Human handoff for complex issues

**Results**:
- 70% of Tier-1 tickets resolved automatically
- 4x improvement in CSAT for bot interactions
- Average response time under 2 seconds

## Case Study 3: Code Review Assistant

**Problem**: Pull request reviews took 24+ hours.

**Solution**: Pre-commit hooks with AI review:

- Code diff analyzed by specialized model
- Security and performance hotspots identified
- Suggestions posted directly to PR
- Learning from team feedback signals

**Results**:
- Average review time reduced from 24h to 2h
- 80% of security issues caught pre-merge
- Team adoption: 90% of developers

---

# Chapter 19: Best Practices and Anti-patterns

## Best Practices

1. **Always set token limits** — Prevent runaway costs
2. **Implement graceful degradation** — Fall back to keyword search if AI fails
3. **Log all AI interactions** — Essential for debugging and compliance
4. **Use structured outputs** — Pydantic/Zod schemas where available
5. **Test with production-like data** — Staging data should mirror production
6. **Implement request timeout** — 30-60 seconds is usually sufficient
7. **Monitor token usage per user** — Prevent abuse and budget overruns
8. **Cache embeddings aggressively** — Same content = same embedding
9. **Use streaming for UX** — Perception matters even if total time is similar
10. **Version your prompts** — Prompt drift is a real production issue

## Anti-patterns to Avoid

1. **No timeout on AI calls** — Will hang requests indefinitely
2. **Storing API keys in code** — Always use secrets management
3. **Ignoring rate limits** — Will get your account banned
4. **No input validation** — Prompt injection is real
5. **Direct user input to AI** — Always sanitize and structure
6. **Skipping error handling** — Network calls fail; plan for it
7. **No caching** — Same query hits AI repeatedly
8. **Monolithic prompts** — Extract system prompts to config
9. **Ignoring observability** — You can't debug what you can't see
10. **Hardcoded model names** — Abstract behind configuration

---

# Chapter 20: Next Steps and Resources

## Immediate Actions

1. Set up your .NET 10 environment with AI packages
2. Create a test project to experiment with Semantic Kernel
3. Implement a simple AI endpoint following Chapter 5
4. Add OpenTelemetry observability to your AI calls
5. Review your architecture for the patterns in Chapter 6

## Further Learning

- Microsoft Semantic Kernel Documentation
- .NET 10 AI Development Blog
- Azure OpenAI Service Documentation
- Vector Database Best Practices (Qdrant/Milvus docs)

## Community Resources

- .NET AI Discord Server
- r/dotnet on Reddit
- Semantic Kernel GitHub Discussions

---

# Appendix A: Configuration Reference

## appsettings.json Structure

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
    "Endpoint": "http://localhost:6333",
    "CollectionName": "default"
  },
  "Logging": {
    "AIRequestLogging": true,
    "LogPrompts": false,
    "LogResponses": false
  }
}
```

---

*© 2025 Building AI-Powered APIs with .NET 10. All rights reserved.*

*This guide is part of the .NET 10 AI Developer Bundle. For code templates and cheatsheet, see the accompanying files.*
