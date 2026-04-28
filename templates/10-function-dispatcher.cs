// Template 10: Function Calling / Tool Use Dispatcher
// Handles OpenAI/Anthropic-style function calls with a typed tool registry and execution engine

using System.Text.Json;
using System.Text.Json.Serialization;

// === Tool Definitions ===

public abstract class AIFunction
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement[] Parameters { get; }
    public abstract Type ParameterType { get; }
    public abstract Task<object?> ExecuteAsync(JsonElement parameters, CancellationToken ct);
}

public class FunctionRegistry
{
    private readonly Dictionary<string, AIFunction> _functions = new();

    public void Register(AIFunction function)
    {
        _functions[function.Name] = function;
    }

    public AIFunction? Get(string name) => _functions.GetValueOrDefault(name);

    public IReadOnlyDictionary<string, AIFunction> All => _functions;

    public JsonElement GetToolsSpecification()
    {
        var tools = _functions.Values.Select(f => JsonSerializer.SerializeToElement(new
        {
            type = "function",
            function = new
            {
                name = f.Name,
                description = f.Description,
                parameters = new
                {
                    type = "object",
                    properties = f.Parameters.ToDictionary(p => p.GetProperty("name").GetString()!, p => new { p }),
                    required = f.Parameters.Where(p => p.GetProperty("required").GetBoolean()).Select(p => p.GetProperty("name").GetString())
                }
            }
        }));
        return JsonSerializer.SerializeToElement(tools);
    }
}

// === Concrete Tool Implementations ===

public class GetWeatherFunction : AIFunction
{
    public override string Name => "get_weather";
    public override string Description => "Get the current weather for a location.";

    public override JsonElement[] Parameters => JsonSerializer.SerializeToElement(new[]
    {
        new { name = "location", type = "string", description = "City name, e.g. London", required = true },
        new { name = "unit", type = "string", enum = new[]{"celsius","fahrenheit"}, description = "Temperature unit", required = false }
    }).AsArray().EnumerateArray().ToArray();

    public override Type ParameterType => typeof(WeatherParams);

    public record WeatherParams(string Location, string? Unit = "celsius");

    public override async Task<object?> ExecuteAsync(JsonElement parameters, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<WeatherParams>(parameters);
        // In production: call a real weather API
        await Task.Delay(100, ct); // simulate API call
        return new { temperature = 22, condition = "partly cloudy", humidity = 65, location = p.Location, unit = p.Unit ?? "celsius" };
    }
}

public class GetTimeFunction : AIFunction
{
    public override string Name => "get_time";
    public override string Description => "Get the current time and date for a timezone.";

    public override JsonElement[] Parameters => JsonSerializer.SerializeToElement(new[]
    {
        new { name = "timezone", type = "string", description = "IANA timezone, e.g. Europe/London", required = true }
    }).AsArray().EnumerateArray().ToArray();

    public override Type ParameterType => typeof(TimeParams);

    public record TimeParams(string Timezone);

    public override Task<object?> ExecuteAsync(JsonElement parameters, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<TimeParams>(parameters)!;
        var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(p.Timezone));
        return Task.FromResult<object?>(new { datetime = now.ToString("O"), timezone = p.Timezone, time = now.ToString("HH:mm:ss") });
    }
}

public class WebSearchFunction : AIFunction
{
    public override string Name => "web_search";
    public override string Description => "Search the web for information.";

    public override JsonElement[] Parameters => JsonSerializer.SerializeToElement(new[]
    {
        new { name = "query", type = "string", description = "Search query", required = true },
        new { name = "max_results", type = "integer", description = "Max results to return", required = false }
    }).AsArray().EnumerateArray().ToArray();

    public override Type ParameterType => typeof(SearchParams);

    public record SearchParams(string Query, int MaxResults = 5);

    public override async Task<object?> ExecuteAsync(JsonElement parameters, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<SearchParams>(parameters)!;
        // In production: call a real search API (Bing, Google, DuckDuckGo)
        await Task.Delay(200, ct);
        return new { query = p.Query, results = new[] { new { title = "Result 1", url = "https://example.com/1", snippet = "..." }, new { title = "Result 2", url = "https://example.com/2", snippet = "..." } } };
    }
}

public class CalculatorFunction : AIFunction
{
    public override string Name => "calculate";
    public override string Description => "Evaluate a mathematical expression.";

    public override JsonElement[] Parameters => JsonSerializer.SerializeToElement(new[]
    {
        new { name = "expression", type = "string", description = "Mathematical expression, e.g. 2+2*3", required = true }
    }).AsArray().EnumerateArray().ToArray();

    public override Type ParameterType => typeof(CalcParams);

    public record CalcParams(string Expression);

    public override Task<object?> ExecuteAsync(JsonElement parameters, CancellationToken ct)
    {
        var p = JsonSerializer.Deserialize<CalcParams>(parameters)!;
        try
        {
            // WARNING: eval in production use a safe expression evaluator, not DataTable.Compute
            var result = Convert.ToDouble(new DataTable().Compute(p.Expression, null));
            return Task.FromResult<object?>(new { expression = p.Expression, result });
        }
        catch (Exception ex)
        {
            return Task.FromResult<object?>(new { expression = p.Expression, error = ex.Message });
        }
    }
}

// === Tool Call Executor ===

public class ToolCallExecutor
{
    private readonly FunctionRegistry _registry;
    private readonly ILogger<ToolCallExecutor> _logger;

    public ToolCallExecutor(FunctionRegistry registry, ILogger<ToolCallExecutor> logger)
    {
        _registry = registry;
        _logger = logger;
    }

    public async Task<string> ExecuteToolCallAsync(string toolName, JsonElement arguments, CancellationToken ct = default)
    {
        var function = _registry.Get(toolName);
        if (function is null)
        {
            _logger.LogWarning("[ToolCall] Unknown tool: {Tool}", toolName);
            return JsonSerializer.Serialize(new { error = $"Unknown tool: {toolName}" });
        }

        try
        {
            _logger.LogInformation("[ToolCall] Executing {Tool} with args: {Args}", toolName, arguments.GetRawText());
            var result = await function.ExecuteAsync(arguments, ct);
            return JsonSerializer.Serialize(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[ToolCall] Error executing {Tool}", toolName);
            return JsonSerializer.Serialize(new { error = ex.Message });
        }
    }

    public async Task<List<string>> ExecuteAllAsync(IEnumerable<ToolCallRequest> calls, CancellationToken ct = default)
    {
        var tasks = calls.Select(c => ExecuteToolCallAsync(c.Name, c.Arguments, ct));
        var results = await Task.WhenAll(tasks);
        return results.ToList();
    }
}

public record ToolCallRequest(string Name, JsonElement Arguments);

// === OpenAI-style Function Call Handler ===

public class OpenAIFunctionHandler
{
    private readonly FunctionRegistry _registry;
    private readonly ToolCallExecutor _executor;

    public OpenAIFunctionHandler(FunctionRegistry registry, ToolCallExecutor executor)
    {
        _registry = registry;
        _executor = executor;
    }

    public JsonElement GetToolsJson() => _registry.GetToolsSpecification();

    public async Task<string> HandleResponseAsync(string openAIResponse, CancellationToken ct = default)
    {
        // Parse OpenAI function_call from response
        var doc = JsonDocument.Parse(openAIResponse);
        var root = doc.RootElement;

        // Check for tool_calls in the response
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            return openAIResponse;

        var choice = choices[0];
        if (!choice.TryGetProperty("message", out var message))
            return openAIResponse;

        if (!message.TryGetProperty("tool_calls", out var toolCalls))
            return openAIResponse; // No function calls, return as-is

        var toolCallList = toolCalls.EnumerateArray().ToList();
        if (toolCallList.Count == 0)
            return openAIResponse;

        // Execute all tool calls
        var requests = toolCallList.Select(tc => new ToolCallRequest(
            tc.GetProperty("function").GetProperty("name").GetString()!,
            JsonDocument.Parse(tc.GetProperty("function").GetProperty("arguments").GetString()!).RootElement
        )).ToList();

        var results = await _executor.ExecuteAllAsync(requests, ct);

        // Return tool results for next turn
        return JsonSerializer.Serialize(new
        {
            tool_results = requests.Zip(results, (req, res) => new
            {
                tool_call_id = toolCallList.First(tc => 
                    tc.GetProperty("function").GetProperty("name").GetString() == req.Name)
                    .GetProperty("id").GetString(),
                role = "tool",
                name = req.Name,
                content = res
            }).ToList()
        });
    }
}

// === Minimal API Usage ===

var builder = WebApplication.CreateBuilder(args);
var registry = new FunctionRegistry();

// Register tools
registry.Register(new GetWeatherFunction());
registry.Register(new GetTimeFunction());
registry.Register(new WebSearchFunction());
registry.Register(new CalculatorFunction());

builder.Services.AddSingleton(registry);
builder.Services.AddSingleton(sp => new ToolCallExecutor(registry, sp.GetRequiredService<ILogger<ToolCallExecutor>>()));
builder.Services.AddSingleton(sp => new OpenAIFunctionHandler(registry, sp.GetRequiredService<ToolCallExecutor>()));
builder.Services.AddHttpClient("openai");

var app = builder.Build();

app.MapGet("/tools", (FunctionRegistry reg) => reg.All.Values.Select(f => new { f.Name, f.Description }));
app.MapPost("/tools/execute", async (string name, JsonElement args, ToolCallExecutor exec, CancellationToken ct) =>
{
    var result = await exec.ExecuteToolCallAsync(name, args, ct);
    return Results.Ok(result);
});

app.MapPost("/ai/chat-with-tools", async (
    ChatRequest request,
    OpenAIFunctionHandler handler,
    HttpClient http,
    CancellationToken ct) =>
{
    // Add tools to request
    var requestObj = new Dictionary<string, object>(request.ToDictionary());
    requestObj["tools"] = JsonSerializer.Deserialize<object>(handler.GetToolsJson().GetRawText());

    // First API call
    var response = await http.PostAsJsonAsync("https://api.openai.com/v1/chat/completions", requestObj, ct);
    var responseBody = await response.Content.ReadAsStringAsync(ct);

    // Handle function calls
    var result = await handler.HandleResponseAsync(responseBody, ct);

    return Results.Ok(result);
});

app.Run();
