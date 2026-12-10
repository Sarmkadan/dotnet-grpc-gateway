#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.AspNetCore.Authentication;

namespace DotNetGrpcGateway.Options;

/// <summary>
/// Options for API key (Bearer token) authentication.
/// </summary>
public class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>
    /// Allowed API keys, bound from <c>Gateway:Authentication:ApiKeys</c>.
    /// Keys are case-sensitive. An empty set rejects every authenticated request.
    /// </summary>
    public ISet<string> ApiKeys { get; set; } = new HashSet<string>(StringComparer.Ordinal);
}
