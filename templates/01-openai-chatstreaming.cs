// 01-openai-chatstreaming.cs
// OpenAI Chat Streaming — .NET 10 Source Generator + Streaming
// Build: dotnet run --project /mnt/d/Projects2026/PlayWithHermes/3/info-product/templates

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace OpenAI.ChatStreaming;

// ─── Domain Models ─────────────────────────────────────────────────────────────

public sealed record ChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content,
    [property: JsonPropertyName("name")] string? Name = null
);

public sealed record ChatCompletionRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] List<ChatMessage> Messages,
    [property: JsonPropertyName("stream")] bool Stream = true,
    [property: JsonPropertyName("temperature")] float Temperature = 0.7f,
    [property: JsonPropertyName("max_tokens")] int MaxTokens = 2048,
    [property: JsonPropertyName("top_p")] float TopP = 1.0f,
    [property: JsonPropertyName("frequency_penalty")] float FrequencyPenalty = 0.0f,
    [property: JsonPropertyName("presence_penalty")] float PresencePenalty = 0.0f,
    [property: JsonPropertyName("user")] string? User = null,
    [property: JsonPropertyName("tools")] List<Tool>? Tools = null,
    [property: JsonPropertyName("tool_choice")] object? ToolChoice = null
);

public sealed record Tool(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("function")] FunctionDefinition Function
);

public sealed record FunctionDefinition(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("parameters")] JsonElement Parameters
);

public sealed record ChatCompletionChunk(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("choices")] List<Choice> Choices
);

public sealed record Choice(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("delta")] Delta Delta,
    [property: JsonPropertyName("finish_reason")] string? FinishReason
);

public sealed record Delta(
    [property: JsonPropertyName("role")] string? Role = null,
    [property: JsonPropertyName("content")] string? Content = null,
    [property: JsonPropertyName("tool_calls")] List<ToolCall>? ToolCalls = null,
    [property: JsonPropertyName("tool_call_id")] string? ToolCallId = null,
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("index")] int? Index = null
);

public sealed record ToolCall(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("function")] ToolCallFunction Function
);

public sealed record ToolCallFunction(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("arguments")] string Arguments
);

// ─── Transport ─────────────────────────────────────────────────────────────────

public sealed class OpenAIClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly string _baseUrl;

    public OpenAIClient(string apiKey, string? baseUrl = null)
    {
        _apiKey = apiKey;
        _baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.openai.com/v1" : baseUrl.TrimEnd('/');
        _http = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");
        _http.DefaultRequestHeaders.Add("OpenAI-Organization", ""); // placeholder
    }

    public async IAsyncEnumerable<string> StreamChatCompletionsAsync(
        ChatCompletionRequest request,
        CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        });

        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/chat/completions", content, ct);

        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new System.IO.StreamReader(stream);

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrEmpty(line)) continue;
            if (!line.StartsWith("data: ")) continue;

            var payload = line["data ".Length..];
            if (payload == "[DONE]") yield break;

            yield return payload;
        }
    }

    public async Task<string> CompleteAsync(ChatCompletionRequest request, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        });

        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/chat/completions", content, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new System.IO.StreamReader(stream);

        var full = new System.Text.StringBuilder();
        await foreach (var chunk in StreamChatCompletionsAsync(request, ct))
        {
            var parsed = JsonSerializer.Deserialize<ChatCompletionChunk>(chunk);
            var content = parsed?.Choices?.FirstOrDefault()?.Delta?.Content;
            if (!string.IsNullOrEmpty(content))
                full.Append(content);
        }
        return full.ToString();
    }

    public void Dispose() => _http.Dispose();
}

// ─── Program ───────────────────────────────────────────────────────────────────

static class Program
{
    static async Task Main(string[] args)
    {
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "";
        if (string.IsNullOrEmpty(apiKey))
        {
            Console.Error.WriteLine("[ERROR] OPENAI_API_KEY environment variable is not set.");
            return;
        }

        using var client = new OpenAIClient(apiKey);

        // ── Example 1: Simple streaming chat ──────────────────────────────────
        Console.WriteLine("=== Simple Streaming Chat ===");
        Console.WriteLine();

        var request1 = new ChatCompletionRequest(
            Model: "gpt-4o",
            Messages: new List<ChatMessage>
            {
                new("system", "You are a helpful assistant."),
                new("user", "Explain quantum entanglement in one short paragraph.")
            },
            Stream: true,
            Temperature: 0.7f,
            MaxTokens: 300
        );

        Console.Write("[ASSISTANT] ");
        var reply1 = new System.Text.StringBuilder();
        await foreach (var chunk in client.StreamChatCompletionsAsync(request1))
        {
            var parsed = JsonSerializer.Deserialize<ChatCompletionChunk>(chunk);
            var delta = parsed?.Choices?.FirstOrDefault()?.Delta?.Content ?? "";
            if (!string.IsNullOrEmpty(delta))
            {
                Console.Write(delta);
                reply1.Append(delta);
            }
        }
        Console.WriteLine();
        Console.WriteLine();

        // ── Example 2: Streaming with tool definitions ────────────────────────
        Console.WriteLine("=== Streaming with Tool Definitions ===");
        Console.WriteLine();

        var getWeatherParams = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "location": { "type": "string", "description": "City name, e.g. Tokyo" },
                "unit": { "type": "string", "enum": ["celsius", "fahrenheit"] }
              },
              "required": ["location"]
            }
            """);

        var request2 = new ChatCompletionRequest(
            Model: "gpt-4o",
            Messages: new List<ChatMessage>
            {
                new("system", "You are a helpful assistant with access to tools."),
                new("user", "What is the weather in Tokyo?")
            },
            Tools: new List<Tool>
            {
                new Tool(
                    Type: "function",
                    Function: new FunctionDefinition(
                        Name: "get_weather",
                        Description: "Get current weather for a location",
                        Parameters: getWeatherParams
                    )
                )
            },
            Stream: true,
            Temperature: 0.7f,
            MaxTokens: 1024
        );

        Console.Write("[ASSISTANT] ");
        var reply2 = new System.Text.StringBuilder();
        var finishReason = "";

        await foreach (var chunk in client.StreamChatCompletionsAsync(request2))
        {
            var parsed = JsonSerializer.Deserialize<ChatCompletionChunk>(chunk);
            var choice = parsed?.Choices?.FirstOrDefault();

            if (choice?.FinishReason != null)
                finishReason = choice.FinishReason;

            var delta = choice?.Delta;
            if (delta == null) continue;

            // Tool call start
            if (delta.ToolCalls != null)
            {
                foreach (var tc in delta.ToolCalls)
                    Console.Write($"\n[TOOL_CALL id={tc.Id} fn={tc.Function.Name}] ");
            }

            // Tool call argument chunk
            if (!string.IsNullOrEmpty(delta.ToolCallId))
                Console.Write($"\n[TOOL_CALL_ID] {delta.ToolCallId} ");
            if (delta.Name != null)
                Console.Write($"[NAME] {delta.Name} ");

            var content = delta.Content ?? "";
            if (!string.IsNullOrEmpty(content))
            {
                Console.Write(content);
                reply2.Append(content);
            }
        }
        Console.WriteLine();
        Console.WriteLine($"[FINISH_REASON] {finishReason}");
        Console.WriteLine();

        // ── Example 3: Non-streaming complete for comparison ─────────────────
        Console.WriteLine("=== Non-streaming Complete (batch) ===");
        Console.WriteLine();

        var request3 = new ChatCompletionRequest(
            Model: "gpt-4o",
            Messages: new List<ChatMessage>
            {
                new("system", "You are a poet."),
                new("user", "Write a haiku about the sea.")
            },
            Stream: false,
            Temperature: 0.9f,
            MaxTokens: 100
        );

        var batch = await client.CompleteAsync(request3);
        Console.WriteLine($"[POETRY]\n{batch}");
        Console.WriteLine();

        // ── Example 4: Multi-message conversation ───────────────────────────
        Console.WriteLine("=== Multi-message Conversation ===");
        Console.WriteLine();

        var messages = new List<ChatMessage>
        {
            new("system", "You are a concise historian."),
            new("user", "When did the French Revolution begin?"),
            new("assistant", "The French Revolution began on 5 October 1789 (though significant events continued until 1799)."),
            new("user", "Who was the first president of the United States?")
        };

        var request4 = new ChatCompletionRequest(
            Model: "gpt-4o",
            Messages: messages,
            Stream: true,
            Temperature: 0.6f,
            MaxTokens: 150
        );

        Console.Write("[ASSISTANT] ");
        await foreach (var chunk in client.StreamChatCompletionsAsync(request4))
        {
            var parsed = JsonSerializer.Deserialize<ChatCompletionChunk>(chunk);
            var content = parsed?.Choices?.FirstOrDefault()?.Delta?.Content ?? "";
            if (!string.IsNullOrEmpty(content)) Console.Write(content);
        }
        Console.WriteLine();
        Console.WriteLine();

        // ── Example 5: JSON output mode ─────────────────────────────────────
        Console.WriteLine("=== Structured JSON Output ===");
        Console.WriteLine();

        var request5 = new ChatCompletionRequest(
            Model: "gpt-4o",
            Messages: new List<ChatMessage>
            {
                new("system", "You return JSON only. No markdown, no explanation."),
                new("user", @"Give me a JSON object with fields: name (string), age (int), skills (array of strings). Make up realistic data.")
            },
            Stream: false,
            Temperature: 0.7f,
            MaxTokens: 300
        );

        var jsonOut = await client.CompleteAsync(request5);
        Console.WriteLine("[JSON_OUTPUT]");
        Console.WriteLine(jsonOut.Trim());
        Console.WriteLine();

        Console.WriteLine("[DONE] All examples completed.");
    }
}
