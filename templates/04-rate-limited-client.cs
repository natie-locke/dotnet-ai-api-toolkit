// Rate-Limited HTTP Client with token bucket, retry policies, and circuit breaker
// For .NET 10

using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Threading.RateLimiting;

namespace InfoProduct.Templates;

public interface IRateLimitedClient
{
    Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default);
    Task<T> GetAsync<T>(string uri, CancellationToken cancellationToken = default);
    Task<T?> GetAsync<T>(string uri, Func<HttpResponseMessage, Task<T>> reader, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> GetStreamingAsync<T>(string uri, CancellationToken cancellationToken = default) where T : notnull;
    RateLimitStatus GetRateLimitStatus(string resource);
}

public record RateLimitStatus(string Resource, int Remaining, int Limit, TimeSpan? RetryAfter);

public sealed class RateLimitedHttpClient : IRateLimitedClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly TokenBucketRateLimiter _globalLimiter;
    private readonly ConcurrentDictionary<string, TokenBucketRateLimiter> _endpointLimiter = new();
    private readonly IRetryPolicy _retryPolicy;
    private readonly ICircuitBreaker _circuitBreaker;
    private readonly TimeProvider _time;
    private readonly Random _jitter = new();
    private bool _disposed;

    public RateLimitedHttpClient(RateLimitedClientOptions options, HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _time = options.TimeProvider ?? TimeSystem.Time;
        _retryPolicy = options.RetryPolicy ?? new ExponentialBackoffRetryPolicy();
        _circuitBreaker = options.CircuitBreaker ?? new SimpleCircuitBreaker();
        _globalLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = options.GlobalTokensPerSecond,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            TokensPerReplenishment = options.GlobalTokensPerSecond,
            ReplenishmentPeriodType = TokenBucketRateLimiterOptions.ReplenishmentPeriodTypeConsecutive,
            QueueProcessingOrder = QueueProcessingOrder.NewestFirst
        });
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        var resource = request.RequestUri?.PathAndQuery ?? "*";

        await AcquireAsync(resource, cancellationToken).ConfigureAwait(false);

        var attempt = 0;
        Exception? lastException = null;

        while (true)
        {
            var acquired = await _globalLimiter.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
            if (acquired is null)
                await Task.Delay(_globalLimiter.GetStatistics().NextAvailableTime, cancellationToken).ConfigureAwait(false);

            if (_circuitBreaker.IsOpen) throw new CircuitBreakerOpenException(_circuitBreaker);

            try
            {
                var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var retryAfter = ParseRetryAfter(response);
                    if (retryAfter.HasValue)
                    {
                        await Task.Delay(retryAfter.Value, cancellationToken).ConfigureAwait(false);
                        _circuitBreaker.RecordFailure();
                    }

                    if (!await _retryPolicy.ShouldRetryAsync(++attempt, lastException, cancellationToken).ConfigureAwait(false))
                        throw new HttpRequestException($"Request failed after {attempt} attempts", lastException);

                    continue;
                }

                _circuitBreaker.RecordSuccess();
                UpdateRateLimitStatus(resource, response);
                return response;
            }
            catch (Exception ex) when (ex is not CircuitBreakerOpenException)
            {
                lastException = ex;

                if (!await _retryPolicy.ShouldRetryAsync(++attempt, lastException, cancellationToken).ConfigureAwait(false))
                {
                    _circuitBreaker.RecordFailure();
                    throw;
                }

                var delay = await _retryPolicy.GetRetryDelayAsync(attempt, lastException, cancellationToken).ConfigureAwait(false);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<T> GetAsync<T>(string uri, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false);
    }

    public async Task<T?> GetAsync<T>(string uri, Func<HttpResponseMessage, Task<T>> reader, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await reader(response);
    }

    public async IAsyncEnumerable<T> GetStreamingAsync<T>(string uri, [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : notnull
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await foreach (var item in response.Content.ReadFromJsonAsync<IAsyncEnumerable<T>>(cancellationToken).ConfigureAwait(false))
            yield return item;
    }

    public RateLimitStatus GetRateLimitStatus(string resource) =>
        _endpointLimiter.TryGetValue(resource, out var limiter)
            ? new RateLimitStatus(resource, (int)limiter.GetStatistics().AvailableTokens, 0, null)
            : new RateLimitStatus(resource, int.MaxValue, int.MaxValue, null);

    private async Task AcquireAsync(string resource, CancellationToken cancellationToken)
    {
        var limiter = _endpointLimiter.GetOrAdd(resource, _ =>
            new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = 10,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                TokensPerReplenishment = 10,
                ReplenishmentPeriodType = TokenBucketRateLimiterOptions.ReplenishmentPeriodTypeConsecutive,
                QueueProcessingOrder = QueueProcessingOrder.NewestFirst
            }));

        var permit = await limiter.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
        if (permit is null)
        {
            var waitTime = limiter.GetStatistics().NextAvailableTime;
            if (waitTime > TimeSpan.Zero)
                await Task.Delay(waitTime, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Retry-After", out var values))
        {
            if (TimeSpan.TryParse(values.FirstOrDefault(), out var parsed))
                return parsed;
            if (int.TryParse(values.FirstOrDefault(), out var seconds))
                return TimeSpan.FromSeconds(seconds);
        }
        return null;
    }

    private void UpdateRateLimitStatus(string resource, HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
            !response.Headers.TryGetValues("RateLimit-Remaining", out remaining)) return;

        if (!response.Headers.TryGetValues("X-RateLimit-Limit", out var limit) &&
            !response.Headers.TryGetValues("RateLimit-Limit", out limit)) return;

        if (int.TryParse(remaining.FirstOrDefault(), out var rem) &&
            int.TryParse(limit.FirstOrDefault(), out var lim))
        {
            _endpointLimiter[resource] = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = lim,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                TokensPerReplenishment = rem,
                ReplenishmentPeriodType = TokenBucketRateLimiterOptions.ReplenishmentPeriodTypeConsecutive,
                QueueProcessingOrder = QueueProcessingOrder.NewestFirst
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _globalLimiter.Dispose();
        foreach (var l in _endpointLimiter.Values) l.Dispose();
        _http.Dispose();
        GC.SuppressFinalize(this);
    }
}

public class RateLimitedClientOptions
{
    public int GlobalTokensPerSecond { get; init; } = 100;
    public IRetryPolicy? RetryPolicy { get; init; }
    public ICircuitBreaker? CircuitBreaker { get; init; }
    public TimeProvider? TimeProvider { get; init; }
}

public interface IRetryPolicy
{
    Task<bool> ShouldRetryAsync(int attempt, Exception? lastException, CancellationToken cancellationToken);
    Task<TimeSpan> GetRetryDelayAsync(int attempt, Exception? lastException, CancellationToken cancellationToken);
}

public sealed class ExponentialBackoffRetryPolicy : IRetryPolicy
{
    private readonly TimeSpan _baseDelay;
    private readonly TimeSpan _maxDelay;
    private readonly int _maxAttempts;
    private readonly Random _jitter = new();

    public ExponentialBackoffRetryPolicy(TimeSpan? baseDelay = null, TimeSpan? maxDelay = null, int maxAttempts = 5)
    {
        _baseDelay = baseDelay ?? TimeSpan.FromSeconds(1);
        _maxDelay = maxDelay ?? TimeSpan.FromMinutes(2);
        _maxAttempts = maxAttempts;
    }

    public Task<bool> ShouldRetryAsync(int attempt, Exception? lastException, CancellationToken cancellationToken) =>
        Task.FromResult(attempt < _maxAttempts);

    public Task<TimeSpan> GetRetryDelayAsync(int attempt, Exception? lastException, CancellationToken cancellationToken)
    {
        var exponentialDelay = _baseDelay * Math.Pow(2, attempt - 1);
        var cappedDelay = exponentialDelay > _maxDelay ? _maxDelay : exponentialDelay;
        var jitterMs = _jitter.Next(0, 500);
        return Task.FromResult(cappedDelay + TimeSpan.FromMilliseconds(jitterMs));
    }
}

public sealed class LinearBackoffRetryPolicy : IRetryPolicy
{
    private readonly TimeSpan _delayPerAttempt;
    private readonly int _maxAttempts;

    public LinearBackoffRetryPolicy(TimeSpan? delayPerAttempt = null, int maxAttempts = 5)
    {
        _delayPerAttempt = delayPerAttempt ?? TimeSpan.FromSeconds(2);
        _maxAttempts = maxAttempts;
    }

    public Task<bool> ShouldRetryAsync(int attempt, Exception? lastException, CancellationToken cancellationToken) =>
        Task.FromResult(attempt < _maxAttempts);

    public Task<TimeSpan> GetRetryDelayAsync(int attempt, Exception? lastException, CancellationToken cancellationToken) =>
        Task.FromResult(_delayPerAttempt * attempt);
    }

public interface ICircuitBreaker
{
    bool IsOpen { get; }
    void RecordSuccess();
    void RecordFailure();
}

public sealed class SimpleCircuitBreaker : ICircuitBreaker
{
    private int _failureCount;
    private int _successCount;
    private DateTimeOffset _openedAt = DateTimeOffset.MinValue;
    private readonly int _failureThreshold;
    private readonly TimeSpan _openDuration;

    public SimpleCircuitBreaker(int failureThreshold = 5, TimeSpan? openDuration = null)
    {
        _failureThreshold = failureThreshold;
        _openDuration = openDuration ?? TimeSpan.FromMinutes(1);
    }

    public bool IsOpen
    {
        get
        {
            if (_failureCount < _failureThreshold) return false;
            if (_openedAt + _openDuration < DateTimeOffset.UtcNow)
            {
                _openedAt = DateTimeOffset.UtcNow;
                _failureCount = 0;
                return false;
            }
            return true;
        }
    }

    public void RecordSuccess()
    {
        _successCount++;
        if (_successCount >= 3)
        {
            _failureCount = 0;
            _successCount = 0;
        }
    }

    public void RecordFailure()
    {
        _failureCount++;
        if (_failureCount >= _failureThreshold)
            _openedAt = DateTimeOffset.UtcNow;
    }
}

public class CircuitBreakerOpenException : Exception
{
    public ICircuitBreaker CircuitBreaker { get; }
    public CircuitBreakerOpenException(ICircuitBreaker breaker) : base("Circuit breaker is open") => CircuitBreaker = breaker;
}
