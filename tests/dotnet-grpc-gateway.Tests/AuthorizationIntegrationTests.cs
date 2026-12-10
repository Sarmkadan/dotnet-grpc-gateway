#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DotNetGrpcGateway.Domain;
using DotNetGrpcGateway.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Moq;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Runs the real gateway pipeline (Program.cs) in-process to verify that the
/// management API requires an API key while /health and /metrics stay anonymous.
/// </summary>
public class AuthorizationIntegrationTests : IDisposable
{
    private const string GatewayRoutesPath = "/api/gateway/routes";
    private const string HealthPath = "/health";
    private const string MetricsPath = "/metrics";

    private readonly GatewayTestFactory _factory = new();

    [Fact]
    public async Task AddRoute_WithoutAuthorizationHeader_Returns401()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(GatewayRoutesPath, NewRoute());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _factory.GatewayService.Verify(s => s.AddRouteAsync(It.IsAny<GatewayRoute>()), Times.Never);
    }

    [Fact]
    public async Task AddRoute_WithUnknownApiKey_Returns401()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Guid.NewGuid().ToString("N"));

        var response = await client.PostAsJsonAsync(GatewayRoutesPath, NewRoute());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _factory.GatewayService.Verify(s => s.AddRouteAsync(It.IsAny<GatewayRoute>()), Times.Never);
    }

    [Fact]
    public async Task AddRoute_WithConfiguredApiKey_IsAuthorized()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.ApiKey);

        var response = await client.PostAsJsonAsync(GatewayRoutesPath, NewRoute());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        _factory.GatewayService.Verify(s => s.AddRouteAsync(It.IsAny<GatewayRoute>()), Times.Once);
    }

    [Fact]
    public async Task Health_WithoutAuthorizationHeader_Returns200()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync(HealthPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Metrics_WithoutAuthorizationHeader_IsNotChallenged()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync(MetricsPath);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
    }

    public void Dispose() => _factory.Dispose();

    private static GatewayRoute NewRoute() => new() { Pattern = "/test/{id}", TargetServiceId = 1 };

    /// <summary>
    /// Hosts the real Program with a generated API key, a mocked route service and no
    /// background work or database, so the tests only exercise the authentication pipeline.
    /// </summary>
    private sealed class GatewayTestFactory : WebApplicationFactory<Program>
    {
        public string ApiKey { get; } = Guid.NewGuid().ToString("N");

        public Mock<IGatewayService> GatewayService { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused",
                    ["Gateway:Authentication:ApiKeys:0"] = ApiKey
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.RemoveAll<IGatewayService>();

                GatewayService
                    .Setup(s => s.AddRouteAsync(It.IsAny<GatewayRoute>()))
                    .ReturnsAsync((GatewayRoute route) => { route.Id = 1; return route; });
                services.AddSingleton(GatewayService.Object);

                services.Configure<HealthCheckServiceOptions>(
                    options => options.Registrations.Clear());
                services.AddHealthChecks().AddCheck("test", () => HealthCheckResult.Healthy());
            });
        }
    }
}
