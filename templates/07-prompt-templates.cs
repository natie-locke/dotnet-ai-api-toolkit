// Template 07: Prompt Template System with Variables and Versioning
// Manage prompts like code: template registry, variable substitution, versioning
// Supports: {{variable}} syntax, default values, prompt chaining, audit logging

using System.Text.RegularExpressions;

// === Prompt Template Model ===

public record PromptTemplate(
    string Name,
    string Version,
    string SystemPrompt,
    string UserTemplate,
    Dictionary<string, string> DefaultVariables = null!
)
{
    public Dictionary<string, string> DefaultVariables { get; init; } = DefaultVariables ?? new();
}

public record RenderedPrompt(
    string SystemPrompt,
    string UserPrompt,
    Dictionary<string, string> ResolvedVariables,
    string TemplateName,
    string TemplateVersion
);

// === Prompt Registry ===

public class PromptRegistry
{
    private readonly Dictionary<string, List<PromptTemplate>> _templates = new();
    private readonly ILogger<PromptRegistry> _logger;

    public PromptRegistry(ILogger<PromptRegistry> logger) => _logger = logger;

    public void Register(PromptTemplate template)
    {
        var key = template.Name;
        if (!_templates.ContainsKey(key))
            _templates[key] = new List<PromptTemplate>();

        // Check version doesn't already exist
        if (_templates[key].Any(t => t.Version == template.Version))
            throw new InvalidOperationException($"Version {template.Version} already exists for {template.Name}");

        _templates[key].Add(template);
        _logger.LogInformation("Registered prompt {{Name}} v{{Version}}", template.Name, template.Version);
    }

    public PromptTemplate? GetLatest(string name)
    {
        if (!_templates.TryGetValue(name, out var versions))
            return null;
        return versions.MaxBy(t => t.Version);
    }

    public PromptTemplate? Get(string name, string version)
    {
        if (!_templates.TryGetValue(name, out var versions))
            return null;
        return versions.FirstOrDefault(t => t.Version == version);
    }

    public IReadOnlyList<string> ListNames() => _templates.Keys.ToList();

    public IReadOnlyList<string> ListVersions(string name) =>
        _templates.TryGetValue(name, out var versions)
            ? versions.Select(t => t.Version).ToList()
            : new List<string>();
}

// === Template Renderer ===

public class PromptRenderer
{
    private static readonly Regex VariablePattern = new(@"\{\{(\w+)(?::([^}]*))?\}\}", RegexOptions.Compiled);

    public RenderedPrompt Render(PromptTemplate template, Dictionary<string, string>? variables = null)
    {
        variables ??= new Dictionary<string, string>();
        
        // Merge with defaults
        var resolved = new Dictionary<string, string>(template.DefaultVariables);
        foreach (var v in variables) resolved[v.Key] = v.Value;

        // Validate required variables
        var missing = CollectVariables(template.UserTemplate)
            .Concat(CollectVariables(template.SystemPrompt))
            .Where(v => !resolved.ContainsKey(v) && !template.DefaultVariables.ContainsKey(v))
            .ToList();

        if (missing.Count > 0)
            throw new InvalidOperationException($"Missing required variables: {string.Join(", ", missing)}");

        var system = RenderString(template.SystemPrompt, resolved);
        var user = RenderString(template.UserTemplate, resolved);

        return new RenderedPrompt(system, user, resolved, template.Name, template.Version);
    }

    public string RenderString(string template, Dictionary<string, string> variables)
    {
        return VariablePattern.Replace(template, match =>
        {
            var varName = match.Groups[1].Value;
            var defaultValue = match.Groups[2].Success ? match.Groups[2].Value : null!;
            return variables.TryGetValue(varName, out var value) ? value : (defaultValue ?? $"{{{{{varName}}}}");
        });
    }

    public static HashSet<string> CollectVariables(string template)
    {
        var vars = new HashSet<string>();
        foreach (Match m in VariablePattern.Matches(template))
            vars.Add(m.Groups[1].Value);
        return vars;
    }
}

// === Pre-built Templates ===

PromptTemplate CodeReviewTemplate(string version = "1.0.0") => new(
    Name: "code-review",
    Version: version,
    SystemPrompt: "You are an expert code reviewer. Provide concise, actionable feedback.",
    UserTemplate: @"Review the following {{language}} code for:
1. Bugs and security vulnerabilities
2. Performance issues
3. Code quality and readability
4. Best practices violations

Code to review:
```{language}
{{code}}
```

Focus areas: {{focus_areas:general}}",
    DefaultVariables: new() { ["focus_areas"] = "general" }
);

PromptTemplate SqlGeneratorTemplate(string version = "1.0.0") => new(
    Name: "sql-generator",
    Version: version,
    SystemPrompt: "You are an expert SQL developer. Generate efficient, safe SQL queries.",
    UserTemplate: @"Generate a {{dialect}} SQL query for:
Operation: {{operation}}
Tables: {{tables}}
Conditions: {{conditions}}
Requirements: {{requirements}}

Only output the SQL query. No explanations.",
    DefaultVariables: new() { ["dialect"] = "PostgreSQL" }
);

PromptTemplate DocstringGenerator(string version = "1.0.0") => new(
    Name: "docstring-generator",
    Version: version,
    SystemPrompt: "You are a technical writer. Generate clear, concise documentation.",
    UserTemplate: @"Generate a docstring for this {{language}} function:

```{{language}}
{{code}}
```

Style: {{style:google}}
Include: {{includes:params,returns,raises}}",
    DefaultVariables: new() { ["style"] = "google", ["includes"] = "params,returns,raises" }
);

// === DI Registration ===

public static class PromptServiceExtensions
{
    public static IServiceCollection AddPromptRegistry(this IServiceCollection services)
    {
        services.AddSingleton<PromptRegistry>();
        services.AddSingleton<PromptRenderer>();

        // Register built-in templates
        services.PostConfigure<PromptRegistry>(registry =>
        {
            registry.Register(CodeReviewTemplate());
            registry.Register(SqlGeneratorTemplate());
            registry.Register(DocstringGenerator());
        });

        return services;
    }
}

// === Minimal API Usage ===

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddPromptRegistry();
builder.Services.AddSingleton<ILogger<PromptRenderer>>(LoggerFactory.Create(b => b.AddConsole()).CreateLogger<PromptRenderer>());

var app = builder.Build();

app.MapPost("/render/{name}", (string name, string? version, Dictionary<string, string> variables, PromptRegistry registry, PromptRenderer renderer) =>
{
    var template = string.IsNullOrEmpty(version) ? registry.GetLatest(name) : registry.Get(name, version);
    if (template is null) return Results.NotFound(new { error = $"Template '{name}' not found" });

    var rendered = renderer.Render(template, variables);
    return Results.Ok(rendered);
});

app.MapGet("/templates", (PromptRegistry registry) => 
    Results.Ok(registry.ListNames().Select(n => new 
    { 
        name = n, 
        latest = registry.GetLatest(n)!.Version,
        versions = registry.ListVersions(n)
    })));

app.MapPost("/ai/from-template/{name}", async (
    string name,
    Dictionary<string, string> variables,
    PromptRegistry registry,
    PromptRenderer renderer,
    HttpClient aiClient) =>
{
    var template = registry.GetLatest(name);
    if (template is null) return Results.NotFound();

    var rendered = renderer.Render(template, variables);

    var request = new ChatRequest("gpt-4", new()
    {
        new("system", rendered.SystemPrompt),
        new("user", rendered.UserPrompt)
    });

    var response = await aiClient.PostAsJsonAsync("https://api.openai.com/v1/chat/completions", request);
    response.EnsureSuccessStatusCode();
    var chatResponse = await response.Content.ReadFromJsonAsync<ChatResponse>();

    return Results.Ok(new { template = name, rendered, response = chatResponse });
});

app.Run();
