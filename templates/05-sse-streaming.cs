// Server-Sent Events (SSE) Client with automatic reconnection and parsing
// For .NET 10

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace InfoProduct.Templates;

public interface ISseClient
{
    IAsyncEnumerable<SseEvent> ConnectAsync(string url, SseOptions? options = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> ConnectAsync<T>(string url, SseOptions? options = null, CancellationToken cancellationToken = default) where T : notnull;
}

public record SseEvent(string? Id, string? Type, string? Data, string? Retry);

public sealed class SseClient : ISseClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private bool _disposed;

    public SseClient(HttpClient? http = null, TimeProvider? timeProvider = null)
    {
        _http = http ?? new HttpClient();
        _time = timeProvider ?? TimeProvider.System;
    }

    public async IAsyncEnumerable<SseEvent> ConnectAsync(string url, SseOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        options ??= SseOptions.Default;
        var retryCount = 0;
        var lastEventId = options.InitialEventId;
        var backoff = TimeSpan.FromSeconds(1);

        while (!cancellationToken.IsCancellationRequested)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("text/event-stream");
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            request.Headers.Connection.ParseAdd("keep-alive");

            if (!string.IsNullOrEmpty(lastEventId))
                request.Headers.LastEventId.ParseAdd(lastEventId);

            HttpResponseMessage? response = null;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                await foreach (var evt in ReadSseStreamAsync(response.Content, cancellationToken).ConfigureAwait(false))
                {
                    if (!string.IsNullOrEmpty(evt.Id))
                        lastEventId = evt.Id;

                    if (evt.Type == "close" || evt.Data?.StartsWith("[DONE]") == true)
                        yield break;

                    yield return evt;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }
            catch (Exception) when (options.AutoReconnect && retryCount < options.MaxRetries)
            {
                retryCount++;
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
                backoff = backoff * 2 > options.MaxBackoff ? options.MaxBackoff : backoff * 2;
                continue;
            }
            finally
            {
                response?.Dispose();
            }

            break;
        }
    }

    public async IAsyncEnumerable<T> ConnectAsync<T>(string url, SseOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : notnull
    {
        await foreach (var evt in ConnectAsync(url, options, cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrEmpty(evt.Data)) continue;

            T? result = default;
            try
            {
                result = JsonSerializer.Deserialize<T>(evt.Data);
            }
            catch (JsonException) when (options?.SkipMalformedEvents == true)
            {
                continue;
            }

            if (result is not null)
                yield return result;
        }
    }

    private async IAsyncEnumerable<SseEvent> ReadSseStreamAsync(HttpContent content, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var reader = new SseStreamReader(stream, _time);

        await foreach (var evt in reader.ReadEventsAsync(cancellationToken).ConfigureAwait(false))
            yield return evt;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        GC.SuppressFinalize(this);
    }
}

public class SseOptions
{
    public static readonly SseOptions Default = new();

    public bool AutoReconnect { get; init; } = true;
    public int MaxRetries { get; init; } = 10;
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromMinutes(1);
    public string? InitialEventId { get; init; }
    public bool SkipMalformedEvents { get; init; } = true;
    public Encoding? Encoding { get; init; } = Encoding.UTF8;
}

internal sealed class SseStreamReader
{
    private readonly Stream _stream;
    private readonly TimeProvider _time;
    private readonly byte[] _lineBuffer = new byte[4096];
    private readonly Decoder _decoder;

    public SseStreamReader(Stream stream, TimeProvider time)
    {
        _stream = stream;
        _time = time;
        _decoder = Encoding.UTF8.GetDecoder();
    }

    public async IAsyncEnumerable<SseEvent> ReadEventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var eventType = (string?)null;
        var eventId = (string?)null;
        var eventData = new StringBuilder();
        var retry = (string?)null;
        var lineStart = 0;
        var bytesInBuffer = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var buffer = new byte[8192];
            var bytesRead = await _stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);

            if (bytesRead == 0)
            {
                if (eventData.Length > 0)
                    yield return BuildEvent(eventType, eventId, eventData, retry);
                yield break;
            }

            for (var i = 0; i < bytesRead; i++)
            {
                var ch = buffer[i];

                if (ch == '\n')
                {
                    var lineLength = i - lineStart;
                    if (bytesInBuffer > 0)
                    {
                        Array.Copy(_lineBuffer, 0, _lineBuffer, bytesInBuffer, lineLength);
                        bytesInBuffer += lineLength;
                        lineLength = bytesInBuffer;
                    }

                    if (lineLength == 0)
                    {
                        if (eventData.Length > 0)
                        {
                            yield return BuildEvent(eventType, eventId, eventData, retry);
                            eventData.Clear();
                            eventType = null;
                            eventId = null;
                            retry = null;
                        }
                    }
                    else
                    {
                        ParseLine(_lineBuffer.AsSpan(0, lineLength), ref eventType, ref eventId, ref eventData, ref retry);
                    }

                    lineStart = i + 1;
                    bytesInBuffer = 0;
                }
            }

            if (lineStart < bytesRead)
            {
                var remaining = bytesRead - lineStart;
                if (bytesInBuffer > 0)
                    Array.Copy(_lineBuffer, 0, _lineBuffer, bytesInBuffer, lineStart);
                Array.Copy(buffer, lineStart, _lineBuffer, bytesInBuffer > 0 ? bytesInBuffer : 0, remaining);
                bytesInBuffer += remaining;
            }
        }
    }

    private static void ParseLine(Span<byte> line, ref string? eventType, ref string? eventId, ref StringBuilder eventData, ref string? retry)
    {
        var colonIndex = line.IndexOf((byte)':');
        if (colonIndex < 0)
        {
            var fieldName = Encoding.UTF8.GetString(line.Trim());
            if (fieldName == "event")
            {
                // handled below after field/value split
            }
        }
        else
        {
            var fieldName = Encoding.UTF8.GetString(line.Slice(0, colonIndex).Trim());
            var value = line.Length > colonIndex + 1 ? line.Slice(colonIndex + 1).Trim() : ReadOnlySpan<byte>.Empty;
            var valueStr = Encoding.UTF8.GetString(value);

            switch (fieldName)
            {
                case "event":
                    eventType = valueStr;
                    break;
                case "id":
                    eventId = valueStr;
                    break;
                case "data":
                    if (eventData.Length > 0)
                        eventData.Append('\n');
                    eventData.Append(valueStr);
                    break;
                case "retry":
                    retry = valueStr;
                    break;
            }
        }
    }

    private static SseEvent BuildEvent(string? eventType, string? eventId, StringBuilder eventData, string? retry) =>
        new(eventId, eventType, eventData.ToString(), retry);
}

public interface ISseParser
{
    SseEvent Parse(ReadOnlySpan<byte> line);
}

public sealed class SseJsonParser : ISseParser
{
    private readonly JsonSerializerOptions _options;

    public SseJsonParser(JsonSerializerOptions? options = null)
    {
        _options = options ?? new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    }

    public SseEvent Parse(ReadOnlySpan<byte> line)
    {
        var json = JsonSerializer.Deserialize<JsonElement>(line, _options);
        var id = json.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
        var type = json.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;
        var data = json.TryGetProperty("data", out var dataProp) ? dataProp.GetString() : null;
        var retry = json.TryGetProperty("retry", out var retryProp) ? retryProp.GetString() : null;
        return new SseEvent(id, type, data, retry);
    }
}

// Middleware for ASP.NET Core SSE endpoint support
public static class SseEndpointExtensions
{
    public static IEndpointRouteBuilder MapSse<T>(this IEndpointRouteBuilder app, string pattern, Func<HttpContext, CancellationToken, IAsyncEnumerable<T>> handler) where T : notnull
    {
        app.MapGet(pattern, async (HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.Connection = "keep-alive";

            try
            {
                await foreach (var item in handler(context, cancellationToken).ConfigureAwait(false))
                {
                    var json = JsonSerializer.Serialize(item);
                    await context.Response.WriteAsync($"data: {json}\n\n", cancellationToken).ConfigureAwait(false);
                    await context.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Client disconnected
            }
        });

        return app;
    }

    public static async Task SendSseEventAsync(HttpResponse response, SseEvent evt, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(evt.Id))
            await response.WriteAsync($"id: {evt.Id}\n", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(evt.Type))
            await response.WriteAsync($"event: {evt.Type}\n", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(evt.Data))
        {
            foreach (var line in evt.Data.Split('\n'))
                await response.WriteAsync($"data: {line}\n", cancellationToken).ConfigureAwait(false);
        }
        if (!string.IsNullOrEmpty(evt.Retry))
            await response.WriteAsync($"retry: {evt.Retry}\n", cancellationToken).ConfigureAwait(false);
        await response.WriteAsync("\n", cancellationToken).ConfigureAwait(false);
    }
}
