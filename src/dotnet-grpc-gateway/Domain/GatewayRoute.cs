#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.RegularExpressions;

namespace DotNetGrpcGateway.Domain;

/// <summary>
/// Represents a routing rule that maps requests to gRPC services
/// </summary>
public class GatewayRoute
{
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(100);

    private (string Pattern, Regex Regex)? _compiledRegex;

    public int Id { get; set; }

    public string Pattern { get; set; } = null!;

    public int TargetServiceId { get; set; }

    public int Priority { get; set; } = 100;

    public RouteMatchType MatchType { get; set; } = RouteMatchType.ExactMatch;

    public string? Description { get; set; }

    public Dictionary<string, string> Headers { get; set; } = new();

    public Dictionary<string, string> Metadata { get; set; } = new();

    public bool RequiresAuthentication { get; set; } = false;

    public string? AuthorizationPolicy { get; set; }

    public int RateLimitPerMinute { get; set; } = 1000;

    public bool EnableCaching { get; set; } = false;

    public int CacheDurationSeconds { get; set; } = 60;

    public string? RequestTransformationScript { get; set; }

    public string? ResponseTransformationScript { get; set; }

    public bool EnableCompression { get; set; } = true;

    /// <summary>
    /// Optional per-route gRPC channel settings (timeouts, message sizes, TLS overrides).
    /// When <see langword="null"/> the gateway-level defaults apply.
    /// </summary>
    public RouteChannelOptions? ChannelOptions { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;

    public bool IsActive { get; set; } = true;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Pattern))
            throw new InvalidOperationException("Route pattern is required");

        if (TargetServiceId <= 0)
            throw new InvalidOperationException("Target service ID must be valid");

        if (Priority < 0 || Priority > 1000)
            throw new InvalidOperationException("Priority must be between 0 and 1000");

        if (RateLimitPerMinute <= 0)
            throw new InvalidOperationException("Rate limit must be greater than 0");

        if (CacheDurationSeconds < 0)
            throw new InvalidOperationException("Cache duration cannot be negative");
    }

    public bool MatchesRequest(string serviceName, string methodName)
    {
        return MatchesRequest(serviceName, methodName, out _);
    }

    /// <summary>
    /// Determines whether the route matches the given service and method, and reports whether a regex
    /// evaluation was abandoned because it exceeded the match timeout.
    /// </summary>
    /// <param name="serviceName">The gRPC service name.</param>
    /// <param name="methodName">The gRPC method name.</param>
    /// <param name="timedOut">Set to <see langword="true"/> when a <see cref="RouteMatchType.Regex"/> match hit the
    /// 100 ms timeout; the method then returns <see langword="false"/>. Otherwise <see langword="false"/>.</param>
    /// <returns><see langword="true"/> if the route matches; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentException">Thrown when <see cref="RouteMatchType.Regex"/> is used and <see cref="Pattern"/> is not a valid regular expression.</exception>
    internal bool MatchesRequest(string serviceName, string methodName, out bool timedOut)
    {
        timedOut = false;
        var input = $"{serviceName}.{methodName}";

        switch (MatchType)
        {
            case RouteMatchType.ExactMatch:
                return Pattern == input;
            case RouteMatchType.Prefix:
                return input.StartsWith(Pattern, StringComparison.Ordinal);
            case RouteMatchType.Regex:
                try
                {
                    return GetRegex().IsMatch(input);
                }
                catch (RegexMatchTimeoutException)
                {
                    timedOut = true;
                    return false;
                }
            default:
                return false;
        }
    }

    /// <summary>
    /// Creates the regex used for <see cref="RouteMatchType.Regex"/> routes, with culture-invariant
    /// matching and a bounded match time.
    /// </summary>
    /// <param name="pattern">The regular expression to compile.</param>
    /// <returns>A compiled <see cref="Regex"/> with a 100 ms match timeout.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="pattern"/> is not a valid regular expression.</exception>
    internal static Regex CreateRegex(string pattern)
    {
        return new Regex(pattern, RegexOptions.CultureInvariant, RegexMatchTimeout);
    }

    private Regex GetRegex()
    {
        var cached = _compiledRegex;
        if (cached is { } entry && entry.Pattern == Pattern)
            return entry.Regex;

        var regex = CreateRegex(Pattern);
        _compiledRegex = (Pattern, regex);
        return regex;
    }

    public void UpdateModifiedDate() => ModifiedAt = DateTime.UtcNow;

    // Added ToString override for concise representation
    public override string ToString() =>
        $"GatewayRoute {{ Id = {Id}, Pattern = {Pattern}, TargetServiceId = {TargetServiceId}, Priority = {Priority}, MatchType = {MatchType}, Description = {Description} }}";
}

public enum RouteMatchType
{
    ExactMatch = 0,
    Prefix = 1,
    Regex = 2
}
