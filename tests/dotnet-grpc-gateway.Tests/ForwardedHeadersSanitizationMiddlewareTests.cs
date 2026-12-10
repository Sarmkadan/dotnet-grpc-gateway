#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetGrpcGateway.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Contains unit tests for <see cref="ForwardedHeadersSanitizationMiddleware"/>.
/// </summary>
public class ForwardedHeadersSanitizationMiddlewareTests
{
    private const string StrippedCountProperty = "Count";

    [Fact]
    public async Task InvokeAsync_TeTrailers_KeepsTeHeader()
    {
        var (sut, _) = CreateSut();
        var context = CreateContext();
        context.Request.Headers["TE"] = "trailers";

        await sut.InvokeAsync(context);

        context.Request.Headers.ContainsKey("TE").Should().BeTrue();
        context.Request.Headers["TE"].ToString().Should().Be("trailers");
    }

    [Theory]
    [InlineData("deflate")]
    [InlineData("trailers, deflate")]
    [InlineData("Trailers")]
    public async Task InvokeAsync_TeWithOtherValue_RemovesTeHeader(string teValue)
    {
        var (sut, _) = CreateSut();
        var context = CreateContext();
        context.Request.Headers["TE"] = teValue;

        await sut.InvokeAsync(context);

        context.Request.Headers.ContainsKey("TE").Should().BeFalse();
    }

    [Fact]
    public async Task InvokeAsync_ConnectionListsHeader_RemovesListedHeader()
    {
        var (sut, _) = CreateSut();
        var context = CreateContext();
        context.Request.Headers["Connection"] = "X-Secret";
        context.Request.Headers["X-Secret"] = "value";
        context.Request.Headers["X-Keep"] = "value";

        await sut.InvokeAsync(context);

        context.Request.Headers.ContainsKey("X-Secret").Should().BeFalse();
        context.Request.Headers.ContainsKey("Connection").Should().BeFalse();
        context.Request.Headers.ContainsKey("X-Keep").Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_ConnectionListsTeWithTrailers_KeepsTeHeader()
    {
        var (sut, _) = CreateSut();
        var context = CreateContext();
        context.Request.Headers["Connection"] = "TE";
        context.Request.Headers["TE"] = "trailers";

        await sut.InvokeAsync(context);

        context.Request.Headers.ContainsKey("TE").Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_HopByHopHeaders_LogsStrippedCount()
    {
        var (sut, logger) = CreateSut();
        var context = CreateContext();
        context.Request.Headers["Connection"] = "X-Secret";
        context.Request.Headers["X-Secret"] = "value";
        context.Request.Headers["Keep-Alive"] = "timeout=5";
        context.Request.Headers["Upgrade"] = "h2c";
        context.Request.Headers["TE"] = "trailers";

        await sut.InvokeAsync(context);

        // X-Secret, Connection, Keep-Alive and Upgrade are stripped; TE: trailers is kept and not counted
        var entry = logger.Entries.Single(e => e.Level == LogLevel.Information);
        entry.Properties[StrippedCountProperty].Should().Be(4);
    }

    [Fact]
    public async Task InvokeAsync_ForwardedHeadersOnManyRequests_LogsWarningOnce()
    {
        var (sut, logger) = CreateSut();

        for (var i = 0; i < 25; i++)
        {
            var context = CreateContext();
            context.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
            await sut.InvokeAsync(context);
        }

        logger.Entries.Count(e => e.Level == LogLevel.Warning).Should().Be(1);
    }

    private static (ForwardedHeadersSanitizationMiddleware Sut, FakeLogger<ForwardedHeadersSanitizationMiddleware> Logger) CreateSut()
    {
        var logger = new FakeLogger<ForwardedHeadersSanitizationMiddleware>();
        var sut = new ForwardedHeadersSanitizationMiddleware(_ => Task.CompletedTask, logger);
        return (sut, logger);
    }

    private static DefaultHttpContext CreateContext() => new();
}
