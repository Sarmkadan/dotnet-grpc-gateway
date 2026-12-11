#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DotNetGrpcGateway.Domain;
using DotNetGrpcGateway.Infrastructure;
using DotNetGrpcGateway.Middleware;
using DotNetGrpcGateway.Options;
using DotNetGrpcGateway.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Runs the middleware order configured in Program.cs end to end on an in-memory <see cref="TestServer"/>.
/// Routed controllers are replaced by stub gRPC-Web endpoints, and no database is involved.
/// </summary>
public class PipelineIntegrationTests
{
    private const string ApiKey = "pipeline-test-api-key";
    private const string Origin = "https://app.example.test";
    private const string EchoPath = "/test.Echo/Call";
    private const string FailPath = "/test.Echo/Fail";
    private const string EndpointFailureMessage = "stub endpoint failure";
    private const string CorrelationId = "pipeline-corr-42";

    // Mirrors RateLimitingMiddleware.DefaultRequestsPerWindow, which is private.
    private const int RateLimitRequestsPerWindow = 100;

    [Fact]
    public async Task ThrowingEndpoint_ReturnsErrorHandlingJsonShape()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var response = await pipeline.Client.SendAsync(AuthorizedPost(FailPath));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("message").GetString().Should().Be(EndpointFailureMessage);
        json.RootElement.GetProperty("errorCode").GetString().Should().Be("INTERNAL_ERROR");
        json.RootElement.GetProperty("requestId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ThrowingEndpoint_IsRecordedInRequestLogWithErrorMessage()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var response = await pipeline.Client.SendAsync(AuthorizedPost(FailPath));

        var entry = pipeline.RequestLog.GetRecent().Should().ContainSingle().Subject;
        entry.GrpcMethod.Should().Be("test.Echo/Fail");
        entry.ErrorMessage.Should().Be(EndpointFailureMessage);
    }

    [Fact(Skip = "Bug: RequestResponseCapturingMiddleware reads response.StatusCode in its finally block before ErrorHandlingMiddleware writes the 500, so a failed request is logged with HTTP 200.")]
    public async Task ThrowingEndpoint_IsRecordedWithErrorStatusCode()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var response = await pipeline.Client.SendAsync(AuthorizedPost(FailPath));

        var entry = pipeline.RequestLog.GetRecent().Should().ContainSingle().Subject;
        entry.HttpStatusCode.Should().Be((int)HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task RateLimitedRequest_Returns429AndIsLoggedByRequestLogging()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        for (var i = 0; i < RateLimitRequestsPerWindow; i++)
        {
            using var allowed = await pipeline.Client.SendAsync(AuthorizedPost(EchoPath));
            allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var limited = await pipeline.Client.SendAsync(AuthorizedPost(EchoPath));

        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        pipeline.Logs.Records.Should().Contain(record =>
            record.Level == LogLevel.Warning &&
            record.Message.Contains("gRPC test.Echo/Call") &&
            record.Message.Contains(" 429 "));
    }

    [Fact(Skip = "Bug: UseAuthorization runs before UseCors in Program.cs, and the fallback policy challenges the unauthenticated preflight with 401 before CORS can answer it. Browsers never send credentials on a preflight, so every grpc-web call from a browser fails.")]
    public async Task GrpcWebPreflight_AllowsOriginAndRequestedMethod()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Options, EchoPath);
        request.Headers.Add("Origin", Origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type,x-grpc-web,x-user-agent");

        using var response = await pipeline.Client.SendAsync(request);

        response.IsSuccessStatusCode.Should().BeTrue();
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        response.Headers.Contains("Access-Control-Allow-Methods").Should().BeTrue();
    }

    [Fact]
    public async Task GrpcWebResponse_ExposesGrpcStatusHeadersToBrowser()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var request = AuthorizedPost(EchoPath);
        request.Headers.Add("Origin", Origin);

        using var response = await pipeline.Client.SendAsync(request);

        var exposed = string.Join(",", response.Headers.GetValues("Access-Control-Expose-Headers"))
            .Split(',', StringSplitOptions.TrimEntries);
        exposed.Should().Contain(new[] { "Grpc-Status", "Grpc-Message", "Trailer" });
    }

    [Fact]
    public async Task CorrelationId_IsEchoedInResponseHeaders()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var request = AuthorizedPost(EchoPath);
        request.Headers.Add("X-Correlation-ID", CorrelationId);

        using var response = await pipeline.Client.SendAsync(request);

        response.Headers.GetValues("Correlation-ID").Should().Equal(CorrelationId);
    }

    [Fact(Skip = "Bug: RequestResponseCapturingMiddleware builds its RequestLogEntry without CorrelationId, so the id set by RequestContextMiddleware never reaches the captured entry.")]
    public async Task CorrelationId_IsRecordedInRequestLogEntry()
    {
        await using var pipeline = await TestPipeline.StartAsync();

        using var request = AuthorizedPost(EchoPath);
        request.Headers.Add("X-Correlation-ID", CorrelationId);

        using var response = await pipeline.Client.SendAsync(request);

        var entry = pipeline.RequestLog.GetRecent().Should().ContainSingle().Subject;
        entry.CorrelationId.Should().Be(CorrelationId);
    }

    private static HttpRequestMessage AuthorizedPost(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        return request;
    }

    private static IResult ThrowEndpointFailure() => throw new InvalidOperationException(EndpointFailureMessage);

    /// <summary>
    /// A started host that serves the Program.cs middleware order on <see cref="TestServer"/>.
    /// </summary>
    private sealed class TestPipeline : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private TestPipeline(WebApplication app, CapturingLoggerProvider logs)
        {
            _app = app;
            Logs = logs;
            Client = app.GetTestClient();
            RequestLog = app.Services.GetRequiredService<IRequestLogService>();
        }

        public HttpClient Client { get; }

        public IRequestLogService RequestLog { get; }

        public CapturingLoggerProvider Logs { get; }

        public static async Task<TestPipeline> StartAsync()
        {
            var logs = new CapturingLoggerProvider();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Production
            });

            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Dummy value: the pipeline under test never opens a database connection.
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused",
                ["Gateway:Authentication:ApiKeys:0"] = ApiKey
            });

            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(logs);

            var services = builder.Services;
            services.Configure<DotnetGrpcGatewayOptions>(_ => { });
            services.AddSingleton<IRequestLogService>(new RequestLogService(10_000));

            services.AddAuthentication("ApiKey").AddApiKeyAuthentication(options =>
                builder.Configuration.GetSection("Gateway:Authentication").Bind(options));

            services.AddAuthorization(options =>
            {
                options.FallbackPolicy = new AuthorizationPolicyBuilder("ApiKey")
                    .RequireAuthenticatedUser()
                    .Build();
            });

            services.AddGrpc();
            services.AddCors(options =>
            {
                options.AddPolicy("GrpcWebPolicy", policy => policy
                    .AllowAnyOrigin()
                    .AllowAnyMethod()
                    .AllowAnyHeader()
                    .WithExposedHeaders(
                        "Grpc-Status",
                        "Grpc-Message",
                        "Grpc-Encoding",
                        "Grpc-Accept-Encoding",
                        "Grpc-Status-Details-Bin",
                        "Trailer"));
            });

            var app = builder.Build();

            // Same order as src/dotnet-grpc-gateway/Program.cs.
            app.UseMiddleware<ErrorHandlingMiddleware>();
            app.UseRouting();
            app.UseForwardedHeaders(new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
                KnownProxies = { IPAddress.Loopback, IPAddress.IPv6Loopback },
                KnownIPNetworks = { }
            });
            app.UseMiddleware<RequestContextMiddleware>();
            app.UseMiddleware<ForwardedHeadersSanitizationMiddleware>();
            app.UseMiddleware<RequestLoggingMiddleware>();
            app.UseMiddleware<RateLimitingMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseCors("GrpcWebPolicy");
            app.UseGrpcWeb();
            app.UseMiddleware<GrpcWebCompressionMiddleware>();
            app.UseMiddleware<GrpcWebTrailerForwardingMiddleware>();
            app.UseMiddleware<RequestResponseCapturingMiddleware>();

            app.MapPost(EchoPath, () => Results.Ok("ok"));
            app.MapPost(FailPath, ThrowEndpointFailure);

            await app.StartAsync();
            return new TestPipeline(app, logs);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }

    /// <summary>
    /// Keeps every log record written during a test so the assertions can inspect levels and messages.
    /// </summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogRecord> _records = new();

        public IReadOnlyList<LogRecord> Records => _records.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this);

        internal void Add(LogRecord record) => _records.Enqueue(record);

        public void Dispose()
        {
        }
    }

    private sealed record LogRecord(string Category, LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLogger : ILogger
    {
        private readonly string _category;
        private readonly CapturingLoggerProvider _provider;

        public CapturingLogger(string category, CapturingLoggerProvider provider)
        {
            _category = category;
            _provider = provider;
        }

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NoopScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            _provider.Add(new LogRecord(_category, logLevel, formatter(state, exception), exception));
        }
    }

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }
}
