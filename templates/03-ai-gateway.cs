// AI Gateway - Unified LLM routing with fallback and health checks
// For .NET 10

using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InfoProduct.Templates;

public interface IAiGateway
{
    Task<AiGatewayResponse> SendAsync(AiGatewayRequest request, CancellationToken cancellationToken = default);
    IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, CancellationToken cancellationToken = default);
    Task<HealthStatus> CheckHealthAsync(string provider, CancellationToken cancellationToken = default);
}

public record AiGatewayRequest
{
    public required string Model { get; init; }
    public required string Prompt { get; init; }
    public float? Temperature { get; init; }
    public int? MaxTokens { get; init; }
    public string? Provider { get; init; } // null = auto-select
    public Dictionary<string, JsonNode>? ExtraParameters { get; init; }
}

public record AiGatewayResponse
{
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public required string Content { get; init; }
    public int TotalTokens { get; init; }
    public bool FromCache { get; init; }
    public long LatencyMs { get; init; }
}

public record HealthStatus(string Provider, bool Healthy, double LatencyMs, string? Error);

public sealed class AiGateway : IAiGateway, IDisposable
{
    private readonly ConcurrentDictionary<string, ILlmProvider> _providers = new();
    private readonly ILlmProvider? _defaultProvider;
    private readonly IResponseCache? _cache;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Random _random = new();
    private bool _disposed;

    public AiGateway(AiGatewayOptions options, HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _time = options.TimeProvider ?? TimeProvider.System;
        _cache = options.Cache;

        foreach (var p in options.Providers)
        {
            var provider = CreateProvider(p, _http, _time);
            _providers[p.Name] = provider;
            if (p.IsDefault || _defaultProvider is null)
                _defaultProvider = provider;
        }
    }

    public async Task<AiGatewayResponse> SendAsync(AiGatewayRequest request, CancellationToken cancellationToken = default)
    {
        var provider = ResolveProvider(request.Provider);
        var cacheKey = BuildCacheKey(request);
        var start = _time.GetElapsedTime();

        if (_cache is not null)
        {
            var cached = await _cache.GetAsync(cacheKey, cancellationToken).ConfigureAwait(false);
            if (cached is not null)
            {
                var elapsed = _time.GetElapsedTime(start);
                return new AiGatewayResponse
                {
                    Provider = provider.Name,
                    Model = request.Model,
                    Content = cached,
                    TotalTokens = 0,
                    FromCache = true,
                    LatencyMs = elapsed.TotalMilliseconds
                };
            }
        }

        try
        {
            var response = await provider.CompletionAsync(request, cancellationToken).ConfigureAwait(false);
            var elapsed = _time.GetElapsedTime(start);

            if (_cache is not null && !response.FromCache)
                await _cache.SetAsync(cacheKey, response.Content, cancellationToken).ConfigureAwait(false);

            return response with { Provider = provider.Name, LatencyMs = elapsed.TotalMilliseconds };
        }
        catch (Exception ex) when (ShouldFallback(ex))
        {
            return await FallbackAsync(provider, request, start, cancellationToken).ConfigureAwait(false);
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var provider = ResolveProvider(request.Provider);

        try
        {
            await foreach (var token in provider.StreamAsync(request, cancellationToken).ConfigureAwait(false))
                yield return token;
        }
        catch (Exception ex) when (ShouldFallback(ex))
        {
            var fallbackProvider = GetFallbackProvider(provider.Name);
            if (fallbackProvider is not null)
            {
                await foreach (var token in fallbackProvider.StreamAsync(request, cancellationToken).ConfigureAwait(false))
                    yield return token;
            }
        }
    }

    public async Task<HealthStatus> CheckHealthAsync(string provider, CancellationToken cancellationToken = default)
    {
        var p = _providers.GetValueOrDefault(provider);
        if (p is null) return new HealthStatus(provider, false, 0, "Provider not found");

        var start = _time.GetElapsedTime();
        try
        {
            await p.PingAsync(cancellationToken).ConfigureAwait(false);
            var elapsed = _time.GetElapsedTime(start);
            return new HealthStatus(provider, true, elapsed.TotalMilliseconds, null);
        }
        catch (Exception ex)
        {
            return new HealthStatus(provider, false, _time.GetElapsedTime(start).TotalMilliseconds, ex.Message);
        }
    }

    private ILlmProvider ResolveProvider(string? requested)
    {
        if (string.IsNullOrEmpty(requested))
            return _defaultProvider ?? throw new InvalidOperationException("No default provider configured");

        if (_providers.TryGetValue(requested, out var provider))
            return provider;

        throw new ArgumentException($"Provider '{requested}' not found. Available: {string.Join(", ", _providers.Keys)}");
    }

    private bool ShouldFallback(Exception ex) => ex is HttpRequestException or TaskCanceledException;

    private async Task<AiGatewayResponse> FallbackAsync(ILlmProvider failed, AiGatewayRequest request, long startTick, CancellationToken cancellationToken)
    {
        var fallback = GetFallbackProvider(failed.Name);
        if (fallback is null) throw new InvalidOperationException($"No fallback available for '{failed.Name}'");

        var response = await fallback.CompletionAsync(request, cancellationToken).ConfigureAwait(false);
        var elapsed = _time.GetElapsedTime(startTick);
        return response with { Provider = fallback.Name, LatencyMs = elapsed.TotalMilliseconds };
    }

    private ILlmProvider? GetFallbackProvider(string failedName)
    {
        var providers = _providers.Values.Where(p => p.Name != failedName).ToList();
        if (providers.Count == 0) return null;
        return providers[_random.Next(providers.Count)];
    }

    private static string BuildCacheKey(AiGatewayRequest request) =>
        $"llm:{request.Provider ?? "auto"}:{request.Model}:{HashPrompt(request.Prompt)}";

    private static string HashPrompt(string prompt) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(prompt)))[..16];

    private static ILlmProvider CreateProvider(ProviderConfig config, HttpClient http, TimeProvider time)
    {
        return config.Backend.ToLowerInvariant() switch
        {
            "openai" => new OpenAiProvider(config, http, time),
            "anthropic" => new AnthropicProvider(config, http, time),
            "ollama" => new OllamaProvider(config, http, time),
            _ => new OpenAiCompatibleProvider(config, http, time)
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        GC.SuppressFinalize(this);
    }
}

public class AiGatewayOptions
{
    public required List<ProviderConfig> Providers { get; init; }
    public IResponseCache? Cache { get; init; }
    public TimeProvider? TimeProvider { get; init; }
}

public record ProviderConfig
{
    public required string Name { get; init; }
    public required string Backend { get; init; } // openai, anthropic, ollama
    public required string ApiKey { get; init; }
    public required string Endpoint { get; init; }
    public bool IsDefault { get; init; }
    public int TimeoutSeconds { get; init; } = 60;
    public string? ModelMapping { get; init; } // alias for default model
}

public interface ILlmProvider
{
    string Name { get; }
    Task<AiGatewayResponse> CompletionAsync(AiGatewayRequest request, CancellationToken cancellationToken);
    IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, CancellationToken cancellationToken);
    Task PingAsync(CancellationToken cancellationToken);
}

internal sealed class OpenAiProvider : ILlmProvider
{
    public string Name { get; }
    private readonly ProviderConfig _config;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public OpenAiProvider(ProviderConfig config, HttpClient http, TimeProvider time)
    {
        Name = config.Name;
        _config = config;
        _http = http;
        _time = time;
        ConfigureHttpClient();
    }

    private void ConfigureHttpClient()
    {
        _http.BaseAddress = new Uri(_config.Endpoint);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);
        _http.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    public async Task<AiGatewayResponse> CompletionAsync(AiGatewayRequest request, CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            temperature = request.Temperature ?? 0.7f,
            max_tokens = request.MaxTokens ?? 2048
        };

        using var response = await _http.PostAsJsonAsync("/v1/chat/completions", payload, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        var tokens = root.GetProperty("usage").GetProperty("total_tokens").GetInt32();

        return new AiGatewayResponse
        {
            Provider = Name,
            Model = model,
            Content = content,
            TotalTokens = tokens,
            FromCache = false,
            LatencyMs = 0
        };
    }

    public async IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            temperature = request.Temperature ?? 0.7f,
            max_tokens = request.MaxTokens ?? 2048,
            stream = true
        };

        using var requestMsg = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(payload)
        };
        requestMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);

        var response = await _http.SendAsync(requestMsg, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(line) || !line.StartsWith("data: ")) continue;
            if (line.Contains("[DONE]")) yield break;

            var json = line["data: ".Length..];
            using var doc = JsonDocument.Parse(json);
            var delta = doc.RootElement.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString();
            if (!string.IsNullOrEmpty(delta))
                yield return delta;
        }
    }

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/v1/models", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}

internal sealed class AnthropicProvider : ILlmProvider
{
    public string Name { get; }
    private readonly ProviderConfig _config;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public AnthropicProvider(ProviderConfig config, HttpClient http, TimeProvider time)
    {
        Name = config.Name;
        _config = config;
        _http = http;
        _time = time;
        ConfigureHttpClient();
    }

    private void ConfigureHttpClient()
    {
        _http.BaseAddress = new Uri(_config.Endpoint);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);
        _http.DefaultRequestHeaders["x-api-key"] = _config.ApiKey;
        _http.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    public async Task<AiGatewayResponse> CompletionAsync(AiGatewayRequest request, CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            temperature = request.Temperature ?? 0.7f,
            max_tokens = request.MaxTokens ?? 2048
        };

        using var response = await _http.PostAsJsonAsync("/v1/messages", payload, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var content = root.GetProperty("content")[0].GetProperty("text").GetString() ?? "";
        var tokens = root.GetProperty("usage").GetProperty("input_tokens").GetInt32() +
                     root.GetProperty("usage").GetProperty("output_tokens").GetInt32();

        return new AiGatewayResponse
        {
            Provider = Name,
            Model = model,
            Content = content,
            TotalTokens = tokens,
            FromCache = false,
            LatencyMs = 0
        };
    }

    public async IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            temperature = request.Temperature ?? 0.7f,
            max_tokens = request.MaxTokens ?? 2048,
            stream = true
        };

        using var requestMsg = new HttpRequestMessage(HttpMethod.Post, "/v1/messages")
        {
            Content = JsonContent.Create(payload)
        };
        requestMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);

        var response = await _http.SendAsync(requestMsg, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(line) || !line.StartsWith("data: ")) continue;
            if (line.Contains("[DONE]")) yield break;

            var json = line["data: ".Length..];
            using var doc = JsonDocument.Parse(json);
            var delta = doc.RootElement.GetProperty("delta", default(JsonElement)).GetProperty("text", default(JsonElement)).GetString();
            if (!string.IsNullOrEmpty(delta))
                yield return delta;
        }
    }

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/v1/messages", HttpMethod.Options, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class OllamaProvider : ILlmProvider
{
    public string Name { get; }
    private readonly ProviderConfig _config;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public OllamaProvider(ProviderConfig config, HttpClient http, TimeProvider time)
    {
        Name = config.Name;
        _config = config;
        _http = http;
        _time = time;
        ConfigureHttpClient();
    }

    private void ConfigureHttpClient()
    {
        _http.BaseAddress = new Uri(_config.Endpoint);
        _http.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    public async Task<AiGatewayResponse> CompletionAsync(AiGatewayRequest request, CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            prompt = request.Prompt,
            temperature = request.Temperature ?? 0.7f,
            options = new { num_predict = request.MaxTokens ?? 2048 }
        };

        using var response = await _http.PostAsJsonAsync("/api/generate", payload, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var content = root.GetProperty("response").GetString() ?? "";

        return new AiGatewayResponse
        {
            Provider = Name,
            Model = model,
            Content = content,
            TotalTokens = 0,
            FromCache = false,
            LatencyMs = 0
        };
    }

    public async IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            prompt = request.Prompt,
            temperature = request.Temperature ?? 0.7f,
            stream = true
        };

        using var requestMsg = new HttpRequestMessage(HttpMethod.Post, "/api/generate")
        {
            Content = JsonContent.Create(payload)
        };

        var response = await _http.SendAsync(requestMsg, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(line)) continue;

            using var doc = JsonDocument.Parse(line);
            var done = doc.RootElement.GetProperty("done").GetBoolean();
            var response_text = doc.RootElement.GetProperty("response").GetString();
            if (!string.IsNullOrEmpty(response_text))
                yield return response_text;

            if (done) yield break;
        }
    }

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/api/tags", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}

internal sealed class OpenAiCompatibleProvider : ILlmProvider
{
    public string Name { get; }
    private readonly ProviderConfig _config;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public OpenAiCompatibleProvider(ProviderConfig config, HttpClient http, TimeProvider time)
    {
        Name = config.Name;
        _config = config;
        _http = http;
        _time = time;
        ConfigureHttpClient();
    }

    private void ConfigureHttpClient()
    {
        _http.BaseAddress = new Uri(_config.Endpoint);
        if (!string.IsNullOrEmpty(_config.ApiKey))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);
        _http.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
    }

    public async Task<AiGatewayResponse> CompletionAsync(AiGatewayRequest request, CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            temperature = request.Temperature ?? 0.7f,
            max_tokens = request.MaxTokens ?? 2048
        };

        using var response = await _http.PostAsJsonAsync("/v1/chat/completions", payload, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";

        return new AiGatewayResponse
        {
            Provider = Name,
            Model = model,
            Content = content,
            TotalTokens = 0,
            FromCache = false,
            LatencyMs = 0
        };
    }

    public async IAsyncEnumerable<string> StreamAsync(AiGatewayRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var model = _config.ModelMapping ?? request.Model;
        var payload = new
        {
            model,
            messages = new[] { new { role = "user", content = request.Prompt } },
            temperature = request.Temperature ?? 0.7f,
            max_tokens = request.MaxTokens ?? 2048,
            stream = true
        };

        using var requestMsg = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(payload)
        };

        var response = await _http.SendAsync(requestMsg, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (string.IsNullOrEmpty(line) || !line.StartsWith("data: ")) continue;
            if (line.Contains("[DONE]")) yield break;

            var json = line["data: ".Length..];
            using var doc = JsonDocument.Parse(json);
            var delta = doc.RootElement.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString();
            if (!string.IsNullOrEmpty(delta))
                yield return delta;
        }
    }

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync("/v1/models", cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }
}

public interface IResponseCache
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
}

public sealed class MemoryResponseCache : IResponseCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private readonly TimeProvider _time;
    private readonly TimeSpan _defaultTtl;

    public MemoryResponseCache(TimeProvider? timeProvider = null, TimeSpan? defaultTtl = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _defaultTtl = defaultTtl ?? TimeSpan.FromMinutes(30);
    }

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(key, out var entry) && entry.ExpiresAt > _time.GetUtcNow())
            return Task.FromResult<string?>(entry.Value);

        _cache.TryRemove(key, out _);
        return Task.FromResult<string?>(null);
    }

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        var entry = new CacheEntry(value, _time.GetUtcNow() + _defaultTtl);
        _cache[key] = entry;
        return Task.CompletedTask;
    }

    private record CacheEntry(string Value, DateTimeOffset ExpiresAt);
}
