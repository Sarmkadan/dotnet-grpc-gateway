#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetGrpcGateway.Infrastructure;
using DotNetGrpcGateway.Middleware;
using DotNetGrpcGateway.Options;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Contains unit tests for the structured logging performed by <see cref="RequestLoggingMiddleware"/>.
/// </summary>
public class RequestLoggingMiddlewareTests
{
    private const string GrpcPath = "/pkg.Inventory/GetItem";
    private const string GrpcMethod = "pkg.Inventory/GetItem";
    private const string Upstream = "10.0.0.5:50051";

    private const int StartedEventId = 1000;
    private const int CompletedNormalEventId = 1002;
    private const int CompletedVerboseEventId = 1003;
    private const int FailedEventId = 1004;

    private static RequestLoggingMiddleware CreateSut(
        FakeLogger<RequestLoggingMiddleware> logger,
        RequestDelegate next,
        RequestLoggingVerbosity verbosity = RequestLoggingVerbosity.Normal,
        bool enabled = true)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new DotnetGrpcGatewayOptions
        {
            RequestLogging = new RequestLoggingOptions { Enabled = enabled, Verbosity = verbosity }
        });

        return new RequestLoggingMiddleware(next, logger, options);
    }

    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = GrpcPath;
        return context;
    }

    private static RequestDelegate Responding(int statusCode) =>
        ctx =>
        {
            ctx.Response.StatusCode = statusCode;
            return Task.CompletedTask;
        };

    /// <summary>
    /// Tests that a completed request produces a start entry with the gRPC method and a completion entry
    /// carrying the upstream address, status code, and duration.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task InvokeAsync_WithCompletedRequest_LogsStartAndCompletionWithMethodUpstreamStatusAndDuration()
    {
        // Arrange
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var context = CreateContext();
        context.Items["UpstreamAddress"] = Upstream;
        var sut = CreateSut(logger, Responding(200));

        // Act
        await sut.InvokeAsync(context);

        // Assert
        var started = logger.Entries.Should().ContainSingle(e => e.EventId.Id == StartedEventId).Subject;
        started.Level.Should().Be(LogLevel.Debug);
        started.Properties["GrpcMethod"].Should().Be(GrpcMethod);

        var completed = logger.Entries.Should().ContainSingle(e => e.EventId.Id == CompletedNormalEventId).Subject;
        completed.Level.Should().Be(LogLevel.Information);
        completed.Properties["GrpcMethod"].Should().Be(GrpcMethod);
        completed.Properties["Upstream"].Should().Be(Upstream);
        completed.Properties["Status"].Should().Be(200);
        completed.Properties["ElapsedMs"].Should().BeOfType<long>()
            .Which.Should().BeGreaterThanOrEqualTo(0);
        completed.Message.Should().Contain(GrpcMethod).And.Contain(Upstream);
    }

    /// <summary>
    /// Tests that the completion entry's level follows the response status code.
    /// </summary>
    /// <param name="statusCode">The HTTP status code returned by the next middleware.</param>
    /// <param name="expectedLevel">The level the completion entry must be logged at.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Theory]
    [InlineData(200, LogLevel.Information)]
    [InlineData(404, LogLevel.Warning)]
    [InlineData(503, LogLevel.Error)]
    public async Task InvokeAsync_WithStatusCode_LogsCompletionAtStatusDerivedLevel(int statusCode, LogLevel expectedLevel)
    {
        // Arrange
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var sut = CreateSut(logger, Responding(statusCode));

        // Act
        await sut.InvokeAsync(CreateContext());

        // Assert
        var completed = logger.Entries.Should().ContainSingle(e => e.EventId.Id == CompletedNormalEventId).Subject;
        completed.Level.Should().Be(expectedLevel);
        completed.Properties["Status"].Should().Be(statusCode);
    }

    /// <summary>
    /// Tests that every entry written during a request carries the correlation ID from <see cref="RequestContextAccessor"/>.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task InvokeAsync_WithRequestContext_AddsCorrelationIdScopeToEveryEntry()
    {
        // Arrange
        RequestContextAccessor.Current = new RequestContext { CorrelationId = "corr-42" };
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var sut = CreateSut(logger, Responding(200));

        try
        {
            // Act
            await sut.InvokeAsync(CreateContext());
        }
        finally
        {
            RequestContextAccessor.Current = null;
        }

        // Assert
        logger.Entries.Should().HaveCount(2);
        logger.Entries.Should().OnlyContain(e =>
            e.Scopes.OfType<Dictionary<string, object>>().Any(s => Equals(s["CorrelationId"], "corr-42")));
    }

    /// <summary>
    /// Tests that the trace identifier is used as the correlation ID when no request context is present.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task InvokeAsync_WithoutRequestContext_UsesTraceIdentifierAsCorrelationId()
    {
        // Arrange
        RequestContextAccessor.Current = null;
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var context = CreateContext();
        var sut = CreateSut(logger, Responding(200));

        // Act
        await sut.InvokeAsync(context);

        // Assert
        logger.Entries.Should().OnlyContain(e =>
            e.Scopes.OfType<Dictionary<string, object>>().Any(s => Equals(s["CorrelationId"], context.TraceIdentifier)));
    }

    /// <summary>
    /// Tests that an exception from the next middleware is logged at Error with the exception attached and is rethrown.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task InvokeAsync_WhenNextThrows_LogsErrorWithExceptionAndRethrows()
    {
        // Arrange
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var boom = new InvalidOperationException("boom");
        var sut = CreateSut(logger, _ => throw boom);

        // Act
        var act = () => sut.InvokeAsync(CreateContext());

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        var failed = logger.Entries.Should().ContainSingle(e => e.EventId.Id == FailedEventId).Subject;
        failed.Level.Should().Be(LogLevel.Error);
        failed.Exception.Should().BeSameAs(boom);
        failed.Properties["GrpcMethod"].Should().Be(GrpcMethod);
        logger.Entries.Should().NotContain(e => e.EventId.Id == CompletedNormalEventId);
    }

    /// <summary>
    /// Tests that the Verbose level reports request and response byte counts.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task InvokeAsync_WithVerboseVerbosity_LogsResponseByteCount()
    {
        // Arrange
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var sut = CreateSut(logger, ctx => ctx.Response.WriteAsync("hello"), RequestLoggingVerbosity.Verbose);

        // Act
        await sut.InvokeAsync(CreateContext());

        // Assert
        var completed = logger.Entries.Should().ContainSingle(e => e.EventId.Id == CompletedVerboseEventId).Subject;
        completed.Properties["ResponseBytes"].Should().Be(5L);
        completed.Properties["RequestBytes"].Should().Be(0L);
    }

    /// <summary>
    /// Tests that nothing is logged and the request still flows through when request logging is disabled.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    [Fact]
    public async Task InvokeAsync_WhenDisabled_LogsNothingAndInvokesNext()
    {
        // Arrange
        var logger = new FakeLogger<RequestLoggingMiddleware>();
        var invoked = false;
        var sut = CreateSut(logger, _ =>
        {
            invoked = true;
            return Task.CompletedTask;
        }, enabled: false);

        // Act
        await sut.InvokeAsync(CreateContext());

        // Assert
        invoked.Should().BeTrue();
        logger.Entries.Should().BeEmpty();
    }
}
