#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using System.Text;
using System.Text.Json;
using DotNetGrpcGateway.Middleware;
using DotNetGrpcGateway.Options;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Contains unit tests for <see cref="RateLimitingMiddleware"/>. Time is controlled through <see cref="ManualTimeProvider"/>.
/// </summary>
public class RateLimitingMiddlewareTests
{
    private const string ClientIp = "203.0.113.10";

    [Fact]
    public async Task InvokeAsync_OverLimit_Returns429WithRetryAfterOfRemainingWindow()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var sut = CreateSut(clock, _ => { calls++; return Task.CompletedTask; }, options => options.RequestsPerWindow = 2);

        await sut.InvokeAsync(CreateContext());
        await sut.InvokeAsync(CreateContext());
        clock.Advance(TimeSpan.FromSeconds(15));

        var context = CreateContext();
        await sut.InvokeAsync(context);

        calls.Should().Be(2);
        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        context.Response.Headers["Retry-After"].ToString().Should().Be("45");

        var body = ReadBody(context);
        body.GetProperty("retryAfterSeconds").GetInt32().Should().Be(45);
        body.GetProperty("clientIp").GetString().Should().Be(ClientIp);
    }

    [Fact]
    public async Task InvokeAsync_AfterWindowElapses_AllowsRequestsAgain()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var sut = CreateSut(clock, _ => { calls++; return Task.CompletedTask; }, options => options.RequestsPerWindow = 1);

        await sut.InvokeAsync(CreateContext());
        var limited = CreateContext();
        await sut.InvokeAsync(limited);
        limited.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);

        clock.Advance(TimeSpan.FromSeconds(60));

        var context = CreateContext();
        await sut.InvokeAsync(context);

        calls.Should().Be(2);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Headers.ContainsKey("Retry-After").Should().BeFalse();
    }

    [Fact]
    public async Task InvokeAsync_ExemptPathOverLimit_IsForwardedAndNotCounted()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var sut = CreateSut(clock, _ => { calls++; return Task.CompletedTask; }, options => options.RequestsPerWindow = 1);

        for (var i = 0; i < 5; i++)
        {
            var health = CreateContext(path: "/health");
            await sut.InvokeAsync(health);
            health.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        }

        await sut.InvokeAsync(CreateContext());
        var limited = CreateContext();
        await sut.InvokeAsync(limited);

        calls.Should().Be(6);
        limited.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task InvokeAsync_OverLimitGrpcRequest_ReturnsTrailersOnlyResourceExhausted()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var sut = CreateSut(clock, _ => { calls++; return Task.CompletedTask; }, options => options.RequestsPerWindow = 1);
        const string grpcContentType = "application/grpc+proto";

        await sut.InvokeAsync(CreateContext(contentType: grpcContentType));
        clock.Advance(TimeSpan.FromSeconds(10));

        var context = CreateContext(contentType: grpcContentType);
        await sut.InvokeAsync(context);

        calls.Should().Be(1);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.ContentType.Should().Be(grpcContentType);
        context.Response.Headers["grpc-status"].ToString().Should().Be("8");
        context.Response.Headers["grpc-message"].ToString().Should().Be("Rate limit exceeded");
        context.Response.Headers["Retry-After"].ToString().Should().Be("50");
        context.Response.Body.Length.Should().Be(0);
    }

    private static RateLimitingMiddleware CreateSut(
        TimeProvider clock,
        Func<HttpContext, Task> next,
        Action<RateLimitingOptions>? configure = null)
    {
        var options = new RateLimitingOptions { RequestsPerWindow = 100, WindowSeconds = 60 };
        configure?.Invoke(options);

        return new RateLimitingMiddleware(
            ctx => next(ctx),
            NullLogger<RateLimitingMiddleware>.Instance,
            new OptionsWrapper<RateLimitingOptions>(options),
            clock);
    }

    private static DefaultHttpContext CreateContext(string path = "/api/test", string? contentType = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.ContentType = contentType;
        context.Connection.RemoteIpAddress = IPAddress.Parse(ClientIp);
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static JsonElement ReadBody(HttpContext context)
    {
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        return JsonDocument.Parse(reader.ReadToEnd()).RootElement.Clone();
    }

    /// <summary>
    /// A <see cref="TimeProvider"/> whose clock only moves when <see cref="Advance"/> is called.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}
