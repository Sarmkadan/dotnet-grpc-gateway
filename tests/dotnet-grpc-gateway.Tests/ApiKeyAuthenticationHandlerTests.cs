#nullable enable

using System.Security.Claims;
using DotNetGrpcGateway.Middleware;
using DotNetGrpcGateway.Options;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Text.Encodings.Web;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Tests for ApiKeyAuthenticationHandler authentication behavior.
/// </summary>
public class ApiKeyAuthenticationHandlerTests
{
    private const string ValidApiKey = "test-key-0001";
    private const string OtherApiKey = "test-key-0002";

    private readonly Mock<ILogger<ApiKeyAuthenticationHandler>> _loggerMock;
    private readonly ILogger<ApiKeyAuthenticationHandlerTests> _logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<ApiKeyAuthenticationHandlerTests>.Instance;
    private readonly ApiKeyAuthenticationHandler _handler;

    public ApiKeyAuthenticationHandlerTests()
    {
        _loggerMock = new Mock<ILogger<ApiKeyAuthenticationHandler>>();
        _handler = CreateSut(ValidApiKey, OtherApiKey);
    }

    private ApiKeyAuthenticationHandler CreateSut(params string[] apiKeys)
    {
        var optionsMonitorMock = new Mock<IOptionsMonitor<ApiKeyAuthenticationOptions>>();
        var loggerFactoryMock = new Mock<ILoggerFactory>();
        var urlEncoderMock = new Mock<UrlEncoder>();

        loggerFactoryMock
            .Setup(x => x.CreateLogger(It.IsAny<string>()))
            .Returns(_loggerMock.Object);

        optionsMonitorMock
            .Setup(x => x.Get(It.IsAny<string>()))
            .Returns(new ApiKeyAuthenticationOptions
            {
                ApiKeys = new HashSet<string>(apiKeys, StringComparer.Ordinal)
            });

        return new ApiKeyAuthenticationHandler(
            optionsMonitorMock.Object,
            loggerFactoryMock.Object,
            urlEncoderMock.Object);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_MissingAuthorizationHeader_ReturnsFailResult()
    {
        _logger.LogInformation("Starting {TestName}", nameof(HandleAuthenticateAsync_MissingAuthorizationHeader_ReturnsFailResult));
        // Arrange
        var context = new DefaultHttpContext();
        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
        result.Failure?.Message.Should().Be("Missing Authorization header");
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_MissingAuthorizationHeader_ReturnsFailResult));
    }

    [Theory]
    [InlineData("Bearer")]
    [InlineData("bearer")]
    [InlineData("BEARER")]
    public async Task HandleAuthenticateAsync_ValidBearerToken_ReturnsSuccessWithClaims(string scheme)
    {
        _logger.LogInformation("Starting {TestName} with scheme {Scheme}", nameof(HandleAuthenticateAsync_ValidBearerToken_ReturnsSuccessWithClaims), scheme);
        ArgumentException.ThrowIfNullOrEmpty(scheme);
        // Arrange
        var token = ValidApiKey;
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"{scheme} {token}";

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeTrue();
        result.Failure.Should().BeNull();

        var principal = result.Principal;
        principal.Should().NotBeNull();
        principal.Identity.Should().NotBeNull();
        principal.Identity.IsAuthenticated.Should().BeTrue();
        principal.Identity.AuthenticationType.Should().Be("ApiKey");

        var claims = principal.Claims.ToList();
        claims.Should().Contain(x => x.Type == ClaimTypes.NameIdentifier && x.Value == token);
        claims.Should().Contain(x => x.Type == "token_type" && x.Value == "api_key");
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_ValidBearerToken_ReturnsSuccessWithClaims));
    }

    [Theory]
    [InlineData(ValidApiKey)]
    [InlineData(OtherApiKey)]
    public async Task HandleAuthenticateAsync_ConfiguredKey_ReturnsSuccess(string apiKey)
    {
        // Arrange
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"Bearer {apiKey}";

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeTrue();
        result.Principal.Should().NotBeNull();
        result.Principal!.Claims.Should().Contain(x => x.Type == ClaimTypes.NameIdentifier && x.Value == apiKey);
    }

    [Theory]
    [InlineData("Bearer ")] // Empty token after space
    [InlineData("Bearer   ")] // Whitespace only after space
    public async Task HandleAuthenticateAsync_MissingToken_ReturnsFailResult(string authHeader)
    {
        _logger.LogInformation("Starting {TestName} with header {AuthHeader}", nameof(HandleAuthenticateAsync_MissingToken_ReturnsFailResult), authHeader);
        ArgumentException.ThrowIfNullOrEmpty(authHeader);
        // Arrange
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = authHeader;

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
        result.Failure?.Message.Should().Be("Missing token");
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_MissingToken_ReturnsFailResult));
    }

    [Theory]
    [InlineData("Basic abc123")]
    [InlineData("Token abc123")]
    [InlineData("ApiKey abc123")]
    [InlineData("Digest abc123")]
    public async Task HandleAuthenticateAsync_InvalidScheme_ReturnsFailResult(string authHeader)
    {
        _logger.LogInformation("Starting {TestName} with header {AuthHeader}", nameof(HandleAuthenticateAsync_InvalidScheme_ReturnsFailResult), authHeader);
        ArgumentException.ThrowIfNullOrEmpty(authHeader);
        // Arrange
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = authHeader;

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
        result.Failure?.Message.Should().Be("Invalid Authorization header format");
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_InvalidScheme_ReturnsFailResult));
    }

    [Theory]
    [InlineData("Bearer not-a-guid")]
    [InlineData("Bearer 12345")]
    [InlineData("Bearer 3f2504e0-4f89-11d3-9a0c-0305e82c3301")] // Valid GUID, but not a configured key
    [InlineData("Bearer TEST-KEY-0001")] // Key comparison is case-sensitive
    public async Task HandleAuthenticateAsync_UnknownApiKey_ReturnsFailResult(string authHeader)
    {
        _logger.LogInformation("Starting {TestName} with header {AuthHeader}", nameof(HandleAuthenticateAsync_UnknownApiKey_ReturnsFailResult), authHeader);
        ArgumentException.ThrowIfNullOrEmpty(authHeader);
        // Arrange
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = authHeader;

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
        result.Failure?.Message.Should().Be("Invalid API key");
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_UnknownApiKey_ReturnsFailResult));
    }

    [Theory]
    [InlineData("BearerX" + ValidApiKey)] // No space after the scheme
    [InlineData("Bearer" + ValidApiKey)] // Scheme glued to the token
    [InlineData("bearerX " + ValidApiKey)] // Wrong scheme with a space after it
    public async Task HandleAuthenticateAsync_SchemeNotExactlyBearerSpace_ReturnsFailResult(string authHeader)
    {
        // Arrange
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = authHeader;

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().NotBeNull();
        result.Failure?.Message.Should().Be("Invalid Authorization header format");
    }

    [Fact]
    public async Task HandleAuthenticateAsync_EmptyKeyList_RejectsConfiguredLookingKey()
    {
        // Arrange
        var handler = CreateSut();
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"Bearer {ValidApiKey}";

        await handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure?.Message.Should().Be("Invalid API key");
    }

    [Fact]
    public async Task HandleAuthenticateAsync_HealthCheckEndpoint_SkipsAuthentication()
    {
        _logger.LogInformation("Starting {TestName}", nameof(HandleAuthenticateAsync_HealthCheckEndpoint_SkipsAuthentication));
        // Arrange
        var context = new DefaultHttpContext();
        context.Request.Path = "/health";

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().BeNull();
        result.Ticket.Should().BeNull();
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_HealthCheckEndpoint_SkipsAuthentication));
    }

    [Fact]
    public async Task HandleAuthenticateAsync_HealthCheckEndpointWithUnknownKey_SkipsAuthentication()
    {
        // Arrange
        var handler = CreateSut();
        var context = new DefaultHttpContext();
        context.Request.Path = "/health";
        context.Request.Headers.Authorization = "Bearer wrong-key";

        await handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await handler.AuthenticateAsync();

        // Assert
        result.Succeeded.Should().BeFalse();
        result.Failure.Should().BeNull();
        result.Ticket.Should().BeNull();
    }

    [Fact]
    public async Task HandleAuthenticateAsync_CaseInsensitiveHeaderName_ReturnsSuccess()
    {
        _logger.LogInformation("Starting {TestName}", nameof(HandleAuthenticateAsync_CaseInsensitiveHeaderName_ReturnsSuccess));
        // Arrange
        var token = ValidApiKey;
        var context = new DefaultHttpContext();
        context.Request.Headers["authorization"] = $"Bearer {token}";

        await _handler.InitializeAsync(
            new AuthenticationScheme("ApiKey", "ApiKey", typeof(ApiKeyAuthenticationHandler)),
            context);

        // Act
        var result = await _handler.AuthenticateAsync();

        // Assert - HTTP headers are case-insensitive, so authentication should succeed
        result.Succeeded.Should().BeTrue();
        result.Failure.Should().BeNull();

        var principal = result.Principal;
        principal.Should().NotBeNull();
        principal.Identity.Should().NotBeNull();
        principal.Identity.IsAuthenticated.Should().BeTrue();
        _logger.LogInformation("Completed {TestName}", nameof(HandleAuthenticateAsync_CaseInsensitiveHeaderName_ReturnsSuccess));
    }
}
