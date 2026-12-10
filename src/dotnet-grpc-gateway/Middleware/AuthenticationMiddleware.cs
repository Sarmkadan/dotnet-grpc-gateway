#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetGrpcGateway.Constants;
using DotNetGrpcGateway.Options;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

namespace DotNetGrpcGateway.Middleware;

/// <summary>
/// Bearer token authentication handler for API authentication.
/// Validates tokens from Authorization header against the configured API keys and establishes user principal.
/// </summary>
public class ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationOptions>
{
    private const string HealthCheckPath = "/health";
    private const string MissingAuthorizationHeaderMessage = "Missing Authorization header";
    private const string InvalidAuthorizationHeaderFormatMessage = "Invalid Authorization header format";
    private const string MissingTokenMessage = "Missing token";
    private const string InvalidApiKeyMessage = "Invalid API key";
    private const string TokenTypeClaimName = "token_type";
    private const string ApiKeyTokenType = "api_key";
    private static readonly string BearerTokenPrefix = GatewayConstants.AuthenticationScheme + " ";

    /// <summary>
    /// Initializes a new instance of the <see cref="ApiKeyAuthenticationHandler"/> class.
    /// </summary>
    /// <param name="options">The monitor for the API key authentication scheme options.</param>
    /// <param name="logger">The logger factory used to create a logger for this handler.</param>
    /// <param name="encoder">The URL encoder used for encoding URLs.</param>
    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<ApiKeyAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(encoder);
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Skip authentication for health check endpoint
        if (Request.Path.StartsWithSegments(HealthCheckPath))
        {
            return AuthenticateResult.NoResult();
        }

        if (!Request.Headers.TryGetValue(GatewayConstants.HeaderAuthorization, out var authHeader))
        {
            return AuthenticateResult.Fail(MissingAuthorizationHeaderMessage);
        }

        var headerValue = authHeader.ToString();

        if (!headerValue.StartsWith(BearerTokenPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail(InvalidAuthorizationHeaderFormatMessage);
        }

        var token = headerValue[BearerTokenPrefix.Length..].Trim();

        if (string.IsNullOrEmpty(token))
        {
            return AuthenticateResult.Fail(MissingTokenMessage);
        }

        if (!IsAllowedApiKey(token))
        {
            return AuthenticateResult.Fail(InvalidApiKeyMessage);
        }

        // Create principal with token as claim
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, token),
            new Claim(TokenTypeClaimName, ApiKeyTokenType)
        };

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return await Task.FromResult(AuthenticateResult.Success(ticket));
    }

    /// <summary>
    /// Checks the presented token against every configured key without short-circuiting,
    /// so the comparison time does not reveal which key (if any) matched.
    /// </summary>
    private bool IsAllowedApiKey(string token)
    {
        var presented = Encoding.UTF8.GetBytes(token);
        var allowed = false;

        foreach (var key in Options.ApiKeys)
        {
            allowed |= CryptographicOperations.FixedTimeEquals(presented, Encoding.UTF8.GetBytes(key));
        }

        return allowed;
    }
}

/// <summary>
/// Extension methods for registering API key authentication.
/// </summary>
public static class ApiKeyAuthenticationExtensions
{
    private const string ApiKeyAuthenticationScheme = "ApiKey";

    /// <summary>
    /// Adds API key authentication with no configured keys, which rejects every request.
    /// </summary>
    /// <param name="builder">The authentication builder to add the scheme to.</param>
    /// <returns>The authentication builder for chaining.</returns>
    public static AuthenticationBuilder AddApiKeyAuthentication(this AuthenticationBuilder builder)
    {
        return builder.AddApiKeyAuthentication(options => { });
    }

    /// <summary>
    /// Adds API key authentication and configures the allowed keys.
    /// </summary>
    /// <param name="builder">The authentication builder to add the scheme to.</param>
    /// <param name="configure">Configures <see cref="ApiKeyAuthenticationOptions.ApiKeys"/>.</param>
    /// <returns>The authentication builder for chaining.</returns>
    public static AuthenticationBuilder AddApiKeyAuthentication(
        this AuthenticationBuilder builder,
        Action<ApiKeyAuthenticationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        return builder.AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
            ApiKeyAuthenticationScheme, configure);
    }
}
