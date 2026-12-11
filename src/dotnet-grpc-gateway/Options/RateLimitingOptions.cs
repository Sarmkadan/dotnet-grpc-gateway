#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace DotNetGrpcGateway.Options;

/// <summary>
/// Configuration options for per-client rate limiting, bound from the "Gateway:RateLimiting" section.
/// </summary>
public class RateLimitingOptions
{
    public const string SectionName = "Gateway:RateLimiting";

    /// <summary>
    /// Maximum number of requests a single client IP may make within one window.
    /// Requests beyond this count are rejected until the window resets.
    /// </summary>
    public int RequestsPerWindow { get; set; } = 100;

    /// <summary>
    /// Length of the fixed rate limit window in seconds. Must be greater than 0;
    /// the window of a client starts with its first request after the previous window expired.
    /// </summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>
    /// When <see langword="false"/>, the middleware passes every request through without counting it.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Request paths that bypass rate limiting and are not counted. Matched case-insensitively against the
    /// full request path. Values bound from configuration are added to the default <c>/health</c> entry,
    /// so this default cannot be removed through configuration.
    /// </summary>
    public List<string> ExemptPaths { get; set; } = new() { "/health" };
}
