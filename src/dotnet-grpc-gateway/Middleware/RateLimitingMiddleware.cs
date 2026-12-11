#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Globalization;
using DotNetGrpcGateway.Extensions;
using DotNetGrpcGateway.Options;

namespace DotNetGrpcGateway.Middleware;

/// <summary>
/// Fixed window rate limiting middleware. Prevents API abuse by limiting requests per client.
/// Tracks request counts per IP address with a configurable window and limit, bound from <see cref="RateLimitingOptions"/>.
/// Rejected requests get HTTP 429 with a <c>Retry-After</c> header for plain HTTP, or HTTP 200 with
/// <c>grpc-status</c> 8 (RESOURCE_EXHAUSTED) for gRPC and gRPC-Web requests.
/// </summary>
public class RateLimitingMiddleware
{
    private const int CleanupIntervalSeconds = 60;
    private const string RetryAfterHeader = "Retry-After";
    private const string GrpcStatusHeader = "grpc-status";
    private const string GrpcMessageHeader = "grpc-message";
    private const string RateLimitExceededMessage = "Rate limit exceeded";
    private static readonly string GrpcResourceExhaustedStatus =
        ((int)GrpcStatusCode.ResourceExhausted).ToString(CultureInfo.InvariantCulture);

    private readonly RequestDelegate _next;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly RateLimitingOptions _options;
    private readonly TimeProvider _timeProvider;
    // Key: IP address, Value: (request count, window start time)
    private readonly ConcurrentDictionary<string, (int count, DateTimeOffset windowStart)> _requestTracker = new();
    // UTC ticks of the last expired-entry sweep; updated atomically so only one request sweeps per interval
    private long _lastSweepUtcTicks;

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimitingMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the request pipeline.</param>
    /// <param name="logger">The logger used to record rate limit violations.</param>
    /// <param name="options">The rate limiting options. <see cref="IOptions{TOptions}.Value"/> is read once at construction.</param>
    /// <param name="timeProvider">The clock used for window and sweep timing. Defaults to <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="next"/>, <paramref name="logger"/> or <paramref name="options"/> is null.</exception>
    public RateLimitingMiddleware(RequestDelegate next, ILogger<RateLimitingMiddleware> logger,
        IOptions<RateLimitingOptions> options, TimeProvider? timeProvider = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _lastSweepUtcTicks = _timeProvider.GetUtcNow().UtcTicks;
    }

    /// <summary>
    /// Counts the request against the client's window and either forwards it or rejects it.
    /// Exempt paths and all requests while rate limiting is disabled are forwarded without being counted.
    /// </summary>
    /// <param name="context">The HTTP context of the current request.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.Enabled || IsExemptPath(context.Request.Path))
        {
            await _next(context);
            return;
        }

        var now = _timeProvider.GetUtcNow();
        SweepExpiredEntriesIfDue(now);

        var clientIp = context.GetClientIpAddress();
        var (count, windowStart) = Track(clientIp, now);

        if (count <= _options.RequestsPerWindow)
        {
            await _next(context);
            return;
        }

        // Rate limit exceeded
        var retryAfterSeconds = GetRetryAfterSeconds(windowStart, now);
        _logger.LogWarning("Rate limit exceeded for IP: {ClientIp}", clientIp);

        context.Response.Headers[RetryAfterHeader] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

        if (context.IsGrpcRequest())
        {
            // gRPC reports errors through status trailers, so the rejection is a trailers-only response:
            // HTTP 200 with grpc-status in the headers and no message body.
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = context.Request.ContentType;
            context.Response.Headers[GrpcStatusHeader] = GrpcResourceExhaustedStatus;
            context.Response.Headers[GrpcMessageHeader] = RateLimitExceededMessage;
            return;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.ContentType = "application/json";

        var response = new
        {
            error = RateLimitExceededMessage,
            clientIp,
            retryAfterSeconds
        };

        await context.Response.WriteAsJsonAsync(response);
    }

    private bool IsExemptPath(PathString path)
    {
        return _options.ExemptPaths.Any(exempt => path.Equals(exempt, StringComparison.OrdinalIgnoreCase));
    }

    private (int count, DateTimeOffset windowStart) Track(string clientIp, DateTimeOffset now)
    {
        return _requestTracker.AddOrUpdate(
            clientIp,
            _ => (1, now),
            (_, current) => (now - current.windowStart).TotalSeconds >= _options.WindowSeconds
                ? (1, now)
                : (current.count + 1, current.windowStart));
    }

    /// <summary>
    /// Returns the whole seconds left until the client's current window resets, rounded up, and at least 1.
    /// </summary>
    private int GetRetryAfterSeconds(DateTimeOffset windowStart, DateTimeOffset now)
    {
        var remainingSeconds = (windowStart.AddSeconds(_options.WindowSeconds) - now).TotalSeconds;
        return Math.Max(1, (int)Math.Ceiling(remainingSeconds));
    }

    private void SweepExpiredEntriesIfDue(DateTimeOffset now)
    {
        var lastSweepTicks = Interlocked.Read(ref _lastSweepUtcTicks);
        if (now.UtcTicks - lastSweepTicks < TimeSpan.FromSeconds(CleanupIntervalSeconds).Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastSweepUtcTicks, now.UtcTicks, lastSweepTicks) != lastSweepTicks)
        {
            return;
        }

        // Remove entries whose window ended more than two windows ago (inactive clients)
        var expiredKeys = _requestTracker
            .Where(x => (now - x.Value.windowStart).TotalSeconds > _options.WindowSeconds * 2.0)
            .Select(x => x.Key)
            .ToList();

        foreach (var key in expiredKeys)
        {
            _requestTracker.TryRemove(key, out _);
        }

        if (expiredKeys.Count > 0)
            _logger.LogDebug("Cleaned up {Count} expired rate limit entries", expiredKeys.Count);
    }
}
