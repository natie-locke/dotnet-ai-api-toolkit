// 02-anthropic-functioncalling.cs
// Anthropic Messages API + Tool Use (Function Calling) — .NET 10
// Build: dotnet run --project /mnt/d/Projects2026/PlayWithHermes/3/info-product/templates

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Anthropic.FunctionCalling;

// ─── Domain Models ─────────────────────────────────────────────────────────────

// Request / Response contracts are intentionally close to the Anthropic API surface.

public sealed record MessageRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] List<Message> Messages,
    [property: JsonPropertyName("max_tokens")] int MaxTokens,
    [property: JsonPropertyName("system")] string? System = null,
    [property: JsonPropertyName("temperature")] float? Temperature = null,
    [property: JsonPropertyName("top_p")] float? TopP = null,
    [property: JsonPropertyName("tools")] List<Tool>? Tools = null,
    [property: JsonPropertyName("tool_choice")] ToolChoice? ToolChoice = null,
    [property: JsonPropertyName("stop_sequences")] List<string>? StopSequences = null,
    [property: JsonPropertyName("stream")] bool Stream = true
);

public sealed record Message(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] List<ContentBlock> Content
);

public sealed class ContentBlock
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "text";

    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("input")]
    public JsonElement? Input { get; init; }

    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("code")]
    public string? Code { get; init; }

    public static ContentBlock Text(string text) => new() { Type = "text", Text = text };
    public static ContentBlock ToolResult(string toolUseId, string content) =>
        new() { Type = "tool_result", Id = toolUseId, Input = JsonSerializer.Deserialize<JsonElement>($"\"{content}\"") };
    public static ContentBlock ToolUse(string name, JsonElement input, string? id = null) =>
        new() { Type = "tool_use", Name = name, Input = input, Id = id ?? Guid.NewGuid().ToString("N")[..16] };
}

public sealed record Tool(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("input_schema")] JsonElement InputSchema
);

public sealed record ToolChoice(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("name")] string? Name = null
);

// ─── Streaming Events ──────────────────────────────────────────────────────────

public sealed record MessageStartEvent([property: JsonPropertyName("type")] string Type, [property: JsonPropertyName("message")] Message Message);
public sealed record ContentBlockStartEvent([property: JsonPropertyName("type")] string Type, [property: JsonPropertyName("index")] int Index, [property: JsonPropertyName("content_block")] ContentBlock? ContentBlock);
public sealed record ContentBlockDeltaEvent([property: JsonPropertyName("type")] string Type, [property: JsonPropertyName("index")] int Index, [property: JsonPropertyName("delta")] ContentDelta Delta);
public sealed record ContentBlockStopEvent([property: JsonPropertyName("type")] string Type);
public sealed record MessageStopEvent([property: JsonPropertyName("type")] string Type, [property: JsonPropertyName("stop_reason")] string? StopReason);

public sealed class ContentDelta
{
    [JsonPropertyName("type")] public string Type { get; init; } = "";
    [JsonPropertyName("text")] public string? Text { get; init; }
    [JsonPropertyName("partial_json")] public string? PartialJson { get; init; }
}

public abstract record AnthropicEvent;

public sealed record UnknownEvent(string RawType, JsonElement Data) : AnthropicEvent;

public static class AnthropicEventParser
{
    public static AnthropicEvent Parse(string line)
    {
        if (string.IsNullOrEmpty(line)) return new UnknownEvent("", JsonDocument.Parse("{}").RootElement);

        // line format: "event: <type>" followed by "data: <json>"
        string? eventType = null;
        string? dataJson = null;

        if (line.StartsWith("event: "))
        {
            var parts = line.Split('\n', 2);
            eventType = parts[0]["event: ".Length..].Trim();
            if (parts.Length > 1 && parts[1].StartsWith("data: "))
                dataJson = parts[1]["data: ".Length..].Trim();
        }
        else if (line.StartsWith("data: "))
        {
            dataJson = line["data: ".Length..].Trim();
        }

        if (dataJson == null) return new UnknownEvent(eventType ?? "", JsonDocument.Parse("{}").RootElement);

        using var doc = JsonDocument.Parse(dataJson);
        var root = doc.RootElement;

        if (root.TryGetProperty("type", out var typeProp))
            eventType = typeProp.GetString() ?? eventType ?? "unknown";

        return eventType switch
        {
            "message_start" => new MessageStartEvent(eventType, root),
            "content_block_start" => ParseContentBlockStart(root),
            "content_block_delta" => ParseContentBlockDelta(root),
            "content_block_stop" => new ContentBlockStopEvent(eventType),
            "message_stop" => ParseMessageStop(root),
            _ => new UnknownEvent(eventType, root)
        };
    }

    private static ContentBlockStartEvent ParseContentBlockStart(JsonElement root)
    {
        var idx = root.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
        ContentBlock? cb = null;
        if (root.TryGetProperty("content_block", out var cbElem))
        {
            var t = cbElem.TryGetProperty("type", out var tprop) ? tprop.GetString() : "text";
            cb = new ContentBlock
            {
                Type = t ?? "text",
                Text = cbElem.TryGetProperty("text", out var textElem) ? textElem.GetString() : null,
                Name = cbElem.TryGetProperty("name", out var nameElem) ? nameElem.GetString() : null
            };
        }
        return new ContentBlockStartEvent("content_block_start", idx, cb);
    }

    private static ContentBlockDeltaEvent ParseContentBlockDelta(JsonElement root)
    {
        var idx = root.TryGetProperty("index", out var i) ? i.GetInt32() : 0;
        ContentDelta delta = new();
        if (root.TryGetProperty("delta", out var dElem))
        {
            delta = new ContentDelta
            {
                Type = dElem.TryGetProperty("type", out var dt) ? dt.GetString() ?? "" : "",
                Text = dElem.TryGetProperty("text", out var tt) ? tt.GetString() : null,
                PartialJson = dElem.TryGetProperty("partial_json", out var pj) ? pj.GetString() : null
            };
        }
        return new ContentBlockDeltaEvent("content_block_delta", idx, delta);
    }

    private static MessageStopEvent ParseMessageStop(JsonElement root)
    {
        var sr = root.TryGetProperty("stop_reason", out var srProp) ? srProp.GetString() : null;
        return new MessageStopEvent("message_stop", sr);
    }
}

// ─── Transport ─────────────────────────────────────────────────────────────────

public sealed class AnthropicClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private const string BaseUrl = "https://api.anthropic.com/v1";

    public AnthropicClient(string apiKey)
    {
        _apiKey = apiKey;
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        _http.DefaultRequestHeaders.Add("x-api-key", _apiKey);
        _http.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
        _http.DefaultRequestHeaders.Add("anthropic-dangerous-direct-browser-access", "true");
    }

    public async IAsyncEnumerable<AnthropicEvent> StreamMessageAsync(
        MessageRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        });

        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/messages", content, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        string? currentEventType = null;
        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (line.StartsWith("event: "))
            {
                currentEventType = line["event: ".Length..].Trim();
            }
            else if (line.StartsWith("data: "))
            {
                var dataJson = line["data: ".Length..].Trim();
                var evt = AnthropicEventParser.Parse(line);
                yield return evt;
            }
        }
    }

    public async Task<string> CompleteAsync(MessageRequest request, CancellationToken ct = default)
    {
        request = request with { Stream = false };
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        });

        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/messages", content, ct);
        response.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStringAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;

        var contentBlocks = new List<string>();
        if (root.TryGetProperty("content", out var contentArr))
        {
            foreach (var block in contentArr.EnumerateArray())
            {
                if (block.TryGetProperty("text", out var text))
                    contentBlocks.Add(text.GetString() ?? "");
            }
        }
        return string.Join("", contentBlocks);
    }

    public void Dispose() => _http.Dispose();
}

// ─── Tool Executor ─────────────────────────────────────────────────────────────

public interface IToolExecutor
{
    string Name { get; }
    ValueTask<string> ExecuteAsync(JsonElement input, CancellationToken ct);
}

public sealed class ToolRegistry
{
    private readonly Dictionary<string, IToolExecutor> _tools = new();

    public ToolRegistry Register(IToolExecutor executor) => this;

    public void AddDefault()
    {
        // Built-in sample tools — replace with real implementations.
        _tools["get_weather"] = new GetWeatherExecutor();
        _tools["get_time"] = new GetTimeExecutor();
        _tools["web_search"] = new WebSearchExecutor();
    }

    public bool TryGet(string name, out IToolExecutor? executor) =>
        _tools.TryGetValue(name, out executor);

    public IEnumerable<Tool> ToAnthropicTools()
    {
        return _tools.Select(kv =>
        {
            var (name, executor) = (kv.Key, kv.Value);
            return name switch
            {
                "get_weather" => new Tool(
                    Name: "get_weather",
                    Description: "Get current weather for a specified location.",
                    InputSchema: JsonDocument.Parse("""
                    {"type":"object","properties":{"location":{"type":"string","description":"City name, e.g. Tokyo"},"unit":{"type":"string","enum":["celsius","fahrenheit"]}},"required":["location"]}
                    """).RootElement
                ),
                "get_time" => new Tool(
                    Name: "get_time",
                    Description: "Get current time for a timezone.",
                    InputSchema: JsonDocument.Parse("""
                    {"type":"object","properties":{"timezone":{"type":"string","description":"IANA timezone, e.g. America/New_York"}},"required":["timezone"]}
                    """).RootElement
                ),
                "web_search" => new Tool(
                    Name: "web_search",
                    Description: "Search the web for information.",
                    InputSchema: JsonDocument.Parse("""
                    {"type":"object","properties":{"query":{"type":"string","description":"Search query"}},"required":["query"]}
                    """).RootElement
                ),
                _ => throw new InvalidOperationException($"No schema for tool: {name}")
            };
        });
    }
}

// ─── Built-in Tool Implementations ─────────────────────────────────────────────

sealed class GetWeatherExecutor : IToolExecutor
{
    public string Name => "get_weather";

    public async ValueTask<string> ExecuteAsync(JsonElement input, CancellationToken ct)
    {
        var location = input.TryGetProperty("location", out var loc) ? loc.GetString() : "unknown";
        var unit = input.TryGetProperty("unit", out var u) ? u.GetString() : "celsius";
        // Simulate async I/O
        await Task.Delay(50, ct);
        return $$"""{"location":"{{location}}","temperature":"22","condition":"Partly cloudy","unit":"{{unit}}"}""";
    }
}

sealed class GetTimeExecutor : IToolExecutor
{
    public string Name => "get_time";

    public async ValueTask<string> ExecuteAsync(JsonElement input, CancellationToken ct)
    {
        var tz = input.TryGetProperty("timezone", out var t) ? t.GetString() : "UTC";
        await Task.Delay(30, ct);
        return $$"""{"timezone":"{{tz}}","iso8601":"{{DateTime.UtcNow:O}}"}""";
    }
}

sealed class WebSearchExecutor : IToolExecutor
{
    public string Name => "web_search";

    public async ValueTask<string> ExecuteAsync(JsonElement input, CancellationToken ct)
    {
        var query = input.TryGetProperty("query", out var q) ? q.GetString() : "";
        await Task.Delay(80, ct);
        return $$"""{"query":"{{query}}","results":[{"title":"Sample Result","snippet":"This is a simulated search result for: {{query}}","url":"https://example.com?q={{Uri.EscapeDataString(query ?? "")}}"}]}""";
    }
}

// ─── Tool Calling Loop ─────────────────────────────────────────────────────────

public sealed class ToolCallSession
{
    private readonly AnthropicClient _client;
    private readonly ToolRegistry _registry;

    public ToolCallSession(AnthropicClient client, ToolRegistry registry)
    {
        _client = client;
        _registry = registry;
    }

    public async Task<string> RunAsync(
        string model,
        List<Message> messages,
        string? system = null,
        int maxTokens = 1024,
        int maxIterations = 10,
        CancellationToken ct = default)
    {
        for (int iter = 0; iter < maxIterations; iter++)
        {
            var request = new MessageRequest(
                Model: model,
                Messages: messages,
                MaxTokens: maxTokens,
                System: system,
                Tools: _registry.ToAnthropicTools().ToList(),
                Stream: false
            );

            var raw = await _client.CompleteAsync(request, ct);

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            // Extract text content from response
            string textResponse = "";
            List<ContentBlock> responseBlocks = new();

            if (root.TryGetProperty("content", out var contentArr))
            {
                foreach (var block in contentArr.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "text")
                    {
                        var text = block.TryGetProperty("text", out var textProp) ? textProp.GetString() ?? "" : "";
                        textResponse += text;
                        responseBlocks.Add(ContentBlock.Text(text));
                    }
                    else if (block.TryGetProperty("type", out var tcType) && tcType.GetString() == "tool_use")
                    {
                        var name = block.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        var input = block.TryGetProperty("input", out var inp) ? inp : default;
                        var id = block.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? Guid.NewGuid().ToString("N")[..16] : Guid.NewGuid().ToString("N")[..16];
                        responseBlocks.Add(ContentBlock.ToolUse(name, input, id));
                    }
                }
            }

            // Add assistant message to conversation
            messages.Add(new Message("assistant", responseBlocks));

            // Check if we have tool calls to execute
            var toolCalls = responseBlocks.Where(b => b.Type == "tool_use").ToList();
            if (toolCalls.Count == 0)
            {
                Console.WriteLine($"[TOOL_CALL_SESSION] Completed after {iter + 1} iteration(s).");
                return textResponse;
            }

            Console.WriteLine($"[TOOL_CALL_SESSION] Iteration {iter + 1}: executing {toolCalls.Count} tool call(s).");

            foreach (var tc in toolCalls)
            {
                var toolName = tc.Name ?? "";
                var toolId = tc.Id ?? Guid.NewGuid().ToString("N")[..16];
                var toolInput = tc.Input ?? default;

                if (!_registry.TryGet(toolName, out var executor) || executor == null)
                {
                    messages.Add(new Message("user", new List<ContentBlock>
                    {
                        ContentBlock.ToolResult(toolId, $"Error: unknown tool '{toolName}'")
                    }));
                    continue;
                }

                try
                {
                    var result = await executor.ExecuteAsync(toolInput, ct);
                    Console.WriteLine($"  [TOOL_RESULT] {toolName} -> {result}");
                    messages.Add(new Message("user", new List<ContentBlock>
                    {
                        ContentBlock.ToolResult(toolId, result)
                    }));
                }
                catch (Exception ex)
                {
                    messages.Add(new Message("user", new List<ContentBlock>
                    {
                        ContentBlock.ToolResult(toolId, $"Error: {ex.Message}")
                    }));
                }
            }
        }

        throw new InvalidOperationException($"Tool call session exceeded {maxIterations} iterations.");
    }
}

// ─── Program ───────────────────────────────────────────────────────────────────

static class Program
{
    static async Task Main(string[] args)
    {
        var apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") ?? "";
        if (string.IsNullOrEmpty(apiKey))
        {
            Console.Error.WriteLine("[ERROR] ANTHROPIC_API_KEY environment variable is not set.");
            return;
        }

        // ── Setup ────────────────────────────────────────────────────────────
        using var client = new AnthropicClient(apiKey);
        var registry = new ToolRegistry().AddDefault();
        var session = new ToolCallSession(client, registry);

        // ── Example 1: Simple streaming message ───────────────────────────────
        Console.WriteLine("=== Simple Streaming Message ===");
        Console.WriteLine();

        var messages1 = new List<Message>
        {
            new("user", new List<ContentBlock> { ContentBlock.Text("Explain how a refrigerator works in 3 sentences.") })
        };

        var req1 = new MessageRequest(
            Model: "claude-sonnet-4-20250514",
            Messages: messages1,
            MaxTokens: 300,
            Stream: true
        );

        await foreach (var evt in client.StreamMessageAsync(req1))
        {
            switch (evt)
            {
                case ContentBlockDeltaEvent delta when delta.Delta.Text != null:
                    Console.Write(delta.Delta.Text);
                    break;
                case MessageStopEvent stop:
                    Console.WriteLine();
                    Console.WriteLine($"[STOP_REASON] {stop.StopReason}");
                    break;
            }
        }
        Console.WriteLine();

        // ── Example 2: Tool call session (automatic loop) ─────────────────────
        Console.WriteLine("=== Tool Call Session (Automatic Loop) ===");
        Console.WriteLine();

        var messages2 = new List<Message>
        {
            new("user", new List<ContentBlock> { ContentBlock.Text("What is the weather in Tokyo? Also tell me the current time in New York.") })
        };

        var response2 = await session.RunAsync(
            model: "claude-sonnet-4-20250514",
            messages: messages2,
            system: "You are a helpful assistant with access to tools.",
            maxTokens: 1024
        );

        Console.WriteLine("[FINAL_RESPONSE]");
        Console.WriteLine(response2);
        Console.WriteLine();

        // ── Example 3: Single-turn tool call (explicit) ────────────────────────
        Console.WriteLine("=== Single-Turn Tool Call ===");
        Console.WriteLine();

        var messages3 = new List<Message>
        {
            new("user", new List<ContentBlock> { ContentBlock.Text("What time is it in London?") })
        };

        var req3 = new MessageRequest(
            Model: "claude-sonnet-4-20250514",
            Messages: messages3,
            MaxTokens: 512,
            System: "You have access to a get_time tool.",
            Tools: new List<Tool>
            {
                new Tool(
                    Name: "get_time",
                    Description: "Get current time for a timezone.",
                    InputSchema: JsonDocument.Parse("""
                    {"type":"object","properties":{"timezone":{"type":"string","description":"IANA timezone, e.g. America/New_York"}},"required":["timezone"]}
                    """).RootElement
                )
            },
            Stream: false
        );

        var raw3 = await client.CompleteAsync(req3);
        using var doc3 = JsonDocument.Parse(raw3);
        var root3 = doc3.RootElement;

        if (root3.TryGetProperty("content", out var arr3))
        {
            foreach (var block in arr3.EnumerateArray())
            {
                var t = block.TryGetProperty("type", out var tprop) ? tprop.GetString() : "";
                if (t == "text")
                    Console.WriteLine($"[TEXT] {block.TryGetProperty("text", out var tp) ? tp.GetString() : ""}");
                else if (t == "tool_use")
                    Console.WriteLine($"[TOOL_CALL] name={block.TryGetProperty("name", out var np) ? np.GetString() : ""}, input={block.TryGetProperty("input", out var ip) ? ip.GetRawText() : ""}");
            }
        }
        Console.WriteLine();

        // ── Example 4: Web search tool call ───────────────────────────────────
        Console.WriteLine("=== Web Search Tool Call ===");
        Console.WriteLine();

        var messages4 = new List<Message>
        {
            new("user", new List<ContentBlock> { ContentBlock.Text("Search for the latest news about AI.") })
        };

        var response4 = await session.RunAsync(
            model: "claude-sonnet-4-20250514",
            messages: messages4,
            system: "You are a research assistant.",
            maxTokens: 1024
        );

        Console.WriteLine("[RESEARCH_RESULT]");
        Console.WriteLine(response4);
        Console.WriteLine();

        // ── Example 5: Multi-turn conversation ─────────────────────────────────
        Console.WriteLine("=== Multi-Turn Conversation ===");
        Console.WriteLine();

        var messages5 = new List<Message>
        {
            new("user", new List<ContentBlock> { ContentBlock.Text("What is the capital of France?") })
        };

        var response5 = await session.RunAsync(
            model: "claude-sonnet-4-20250514",
            messages: messages5,
            system: "You are a helpful assistant.",
            maxTokens: 256
        );
        Console.WriteLine($"[ASSISTANT] {response5}");

        messages5.Add(new Message("user", new List<ContentBlock> { ContentBlock.Text("What is its population?") }));

        var response5b = await session.RunAsync(
            model: "claude-sonnet-4-20250514",
            messages: messages5,
            maxTokens: 256
        );
        Console.WriteLine($"[ASSISTANT] {response5b}");
        Console.WriteLine();

        Console.WriteLine("[DONE] All examples completed.");
    }
}
