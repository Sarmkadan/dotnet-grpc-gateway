#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetGrpcGateway.Domain;
using DotNetGrpcGateway.Exceptions;
using DotNetGrpcGateway.Infrastructure;
using DotNetGrpcGateway.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace DotNetGrpcGateway.Tests;

public class RouteResolutionServiceTests
{
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IRouteRepository> _routes = new();
    private readonly Mock<IServiceRegistry> _services = new();
    private readonly Mock<ILogger<RouteResolutionService>> _logger = new();

    public RouteResolutionServiceTests()
    {
        _unitOfWork.SetupGet(u => u.Routes).Returns(_routes.Object);
        _unitOfWork.SetupGet(u => u.Services).Returns(_services.Object);
    }

    private RouteResolutionService CreateSut() => new(_unitOfWork.Object, _logger.Object);

    private static GatewayRoute BuildRoute(
        int id,
        string pattern,
        int serviceId,
        int priority = 100,
        RouteMatchType matchType = RouteMatchType.ExactMatch) => new()
        {
            Id = id,
            Pattern = pattern,
            TargetServiceId = serviceId,
            Priority = priority,
            MatchType = matchType,
            IsActive = true,
            RateLimitPerMinute = 100
        };

    private static GrpcService BuildService(int id, string name, bool isActive = true, bool isHealthy = true) => new()
    {
        Id = id,
        Name = name,
        IsActive = isActive,
        IsHealthy = isHealthy
    };

    [Fact]
    public async Task FindMatchingRouteAsync_SeveralMatches_HighestPriorityWins()
    {
        var low = BuildRoute(1, "Svc.", serviceId: 1, priority: 100, matchType: RouteMatchType.Prefix);
        var high = BuildRoute(2, "Svc.Get", serviceId: 2, priority: 300, matchType: RouteMatchType.Prefix);
        var mid = BuildRoute(3, "^Svc\\..*$", serviceId: 3, priority: 200, matchType: RouteMatchType.Regex);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { mid, low, high });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "GetUser");

        result.Should().NotBeNull();
        result!.Id.Should().Be(2);
        result.TargetServiceId.Should().Be(2);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_EqualPriority_ReturnsFirstRouteInRepositoryOrder()
    {
        // OrderByDescending is a stable sort, so routes with equal priority keep the repository order.
        var first = BuildRoute(1, "Svc.Get", serviceId: 1, priority: 100);
        var second = BuildRoute(2, "Svc.Get", serviceId: 2, priority: 100);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { first, second });
        var sut = CreateSut();

        var firstCall = await sut.FindMatchingRouteAsync("Svc", "Get");
        var secondCall = await sut.FindMatchingRouteAsync("Svc", "Get");

        firstCall!.Id.Should().Be(1);
        secondCall!.Id.Should().Be(1);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_EqualPriority_FollowsRepositoryOrderNotRouteId()
    {
        var lowerId = BuildRoute(1, "Svc.Get", serviceId: 1, priority: 100);
        var higherId = BuildRoute(2, "Svc.Get", serviceId: 2, priority: 100);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { higherId, lowerId });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result!.Id.Should().Be(2);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_InactiveRoute_IsNotConsidered()
    {
        // The service reads routes via GetActiveAsync; an inactive route with higher priority must not be used.
        var active = BuildRoute(1, "Svc.Get", serviceId: 1, priority: 100);
        var inactive = BuildRoute(2, "Svc.", serviceId: 2, priority: 500, matchType: RouteMatchType.Prefix);
        inactive.IsActive = false;
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { active });
        _routes.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { active, inactive });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result!.Id.Should().Be(1);
        _routes.Verify(r => r.GetAllAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_NoMatch_ReturnsNull()
    {
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { BuildRoute(1, "Other.Method", serviceId: 1) });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result.Should().BeNull();
    }

    [Fact]
    public async Task ResolveRouteAsync_NoMatch_ThrowsRouteResolutionException()
    {
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute>());
        var sut = CreateSut();
        Func<Task> act = () => sut.ResolveRouteAsync("Svc", "Get");

        await act.Should().ThrowAsync<RouteResolutionException>()
            .WithMessage("*Svc.Get*No matching route found*");
    }

    [Fact]
    public async Task ResolveRouteAsync_SeveralMatches_ReturnsHighestPriority()
    {
        var low = BuildRoute(1, "Svc.Get", serviceId: 1, priority: 100);
        var high = BuildRoute(2, "Svc.", serviceId: 2, priority: 200, matchType: RouteMatchType.Prefix);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { low, high });
        var sut = CreateSut();

        var result = await sut.ResolveRouteAsync("Svc", "Get");

        result.Id.Should().Be(2);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_ExactAndPrefixSameService_PriorityDecidesWinner()
    {
        var exact = BuildRoute(1, "Svc.Get", serviceId: 7, priority: 100);
        var prefix = BuildRoute(2, "Svc.", serviceId: 7, priority: 200, matchType: RouteMatchType.Prefix);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { exact, prefix });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result!.Id.Should().Be(2);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_ExactRouteHasHigherPriority_ExactWins()
    {
        var exact = BuildRoute(1, "Svc.Get", serviceId: 7, priority: 300);
        var prefix = BuildRoute(2, "Svc.", serviceId: 7, priority: 200, matchType: RouteMatchType.Prefix);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { prefix, exact });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result!.Id.Should().Be(1);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_ExactMatchDoesNotMatchLongerMethodName()
    {
        var exact = BuildRoute(1, "Svc.Get", serviceId: 7, priority: 100);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { exact });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "GetUser");

        result.Should().BeNull();
    }

    [Fact]
    public async Task FindMatchingRouteAsync_PrefixMatchesLongerMethodName_NotSegmentAware()
    {
        // Prefix matching is a plain ordinal StartsWith on "Service.Method", so "Svc.Get" also matches "Svc.GetUser".
        var prefix = BuildRoute(1, "Svc.Get", serviceId: 7, priority: 100, matchType: RouteMatchType.Prefix);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { prefix });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "GetUser");

        result!.Id.Should().Be(1);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_RegexHigherPriorityThanExact_RegexWins()
    {
        var exact = BuildRoute(1, "Svc.Get", serviceId: 7, priority: 100);
        var regex = BuildRoute(2, "^Svc\\.G.*$", serviceId: 7, priority: 300, matchType: RouteMatchType.Regex);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { exact, regex });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result!.Id.Should().Be(2);
    }

    [Fact]
    public async Task FindMatchingRouteAsync_HigherPriorityRegexDoesNotMatch_FallsThroughToLowerPriority()
    {
        var regex = BuildRoute(1, "^Other\\..*$", serviceId: 7, priority: 300, matchType: RouteMatchType.Regex);
        var prefix = BuildRoute(2, "Svc.", serviceId: 7, priority: 100, matchType: RouteMatchType.Prefix);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { regex, prefix });
        var sut = CreateSut();

        var result = await sut.FindMatchingRouteAsync("Svc", "Get");

        result!.Id.Should().Be(2);
    }

    [Fact]
    public async Task ResolveRouteAsync_SecondCallSameMethod_ServedFromCache()
    {
        var route = BuildRoute(1, "Svc.Get", serviceId: 1);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { route });
        var sut = CreateSut();

        var first = await sut.ResolveRouteAsync("Svc", "Get");
        var second = await sut.ResolveRouteAsync("Svc", "Get");

        first.Should().BeSameAs(route);
        second.Should().BeSameAs(route);
        _routes.Verify(r => r.GetActiveAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ResolveRouteAsync_DifferentMethod_IsCacheMiss()
    {
        var route = BuildRoute(1, "Svc.", serviceId: 1, matchType: RouteMatchType.Prefix);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { route });
        var sut = CreateSut();

        await sut.ResolveRouteAsync("Svc", "Get");
        await sut.ResolveRouteAsync("Svc", "Delete");

        _routes.Verify(r => r.GetActiveAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ResolveRouteAsync_NoMatch_IsNotCached()
    {
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute>());
        var sut = CreateSut();
        Func<Task> act = () => sut.ResolveRouteAsync("Svc", "Get");

        await act.Should().ThrowAsync<RouteResolutionException>();
        await act.Should().ThrowAsync<RouteResolutionException>();

        _routes.Verify(r => r.GetActiveAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ResolveRouteAsync_BlankServiceName_ThrowsArgumentException(string? serviceName)
    {
        var sut = CreateSut();
        Func<Task> act = () => sut.ResolveRouteAsync(serviceName!, "Get");

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("serviceName");
        _routes.Verify(r => r.GetActiveAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ResolveTargetServiceAsync_UnknownId_ThrowsServiceNotFoundException()
    {
        _services.Setup(s => s.GetByIdAsync(99)).ReturnsAsync((GrpcService)null!);
        var sut = CreateSut();
        Func<Task> act = () => sut.ResolveTargetServiceAsync(99);

        await act.Should().ThrowAsync<ServiceNotFoundException>();
    }

    [Fact]
    public async Task ResolveTargetServiceAsync_InactiveService_ThrowsServiceUnavailableException()
    {
        _services.Setup(s => s.GetByIdAsync(5)).ReturnsAsync(BuildService(5, "Inventory", isActive: false));
        var sut = CreateSut();
        Func<Task> act = () => sut.ResolveTargetServiceAsync(5);

        await act.Should().ThrowAsync<ServiceUnavailableException>()
            .WithMessage("*Inventory*Service is inactive*");
    }

    [Fact]
    public async Task ResolveTargetServiceAsync_UnhealthyService_ThrowsServiceUnavailableException()
    {
        _services.Setup(s => s.GetByIdAsync(5)).ReturnsAsync(BuildService(5, "Inventory", isHealthy: false));
        var sut = CreateSut();
        Func<Task> act = () => sut.ResolveTargetServiceAsync(5);

        await act.Should().ThrowAsync<ServiceUnavailableException>()
            .WithMessage("*Inventory*health check failed*");
    }

    [Fact]
    public async Task ResolveTargetServiceAsync_ActiveHealthyService_ReturnsService()
    {
        var service = BuildService(5, "Inventory");
        _services.Setup(s => s.GetByIdAsync(5)).ReturnsAsync(service);
        var sut = CreateSut();

        var result = await sut.ResolveTargetServiceAsync(5);

        result.Should().BeSameAs(service);
    }

    [Fact]
    public async Task GetRoutesForServiceAsync_DelegatesToRouteRepository()
    {
        var routes = new List<GatewayRoute> { BuildRoute(1, "Svc.Get", serviceId: 5) };
        _routes.Setup(r => r.GetByServiceIdAsync(5, It.IsAny<CancellationToken>())).ReturnsAsync(routes);
        var sut = CreateSut();

        var result = await sut.GetRoutesForServiceAsync(5);

        result.Should().BeSameAs(routes);
    }

    [Fact]
    public async Task ValidateRouteAccessAsync_AuthRequiredAndNoClient_ThrowsAuthenticationException()
    {
        var route = BuildRoute(1, "Svc.Get", serviceId: 1);
        route.RequiresAuthentication = true;
        var sut = CreateSut();
        Func<Task> act = () => sut.ValidateRouteAccessAsync(route, clientId: null);

        await act.Should().ThrowAsync<AuthenticationException>();
    }

    [Fact]
    public async Task ValidateRouteAccessAsync_AuthRequiredAndClientProvided_Completes()
    {
        var route = BuildRoute(1, "Svc.Get", serviceId: 1);
        route.RequiresAuthentication = true;
        var sut = CreateSut();
        Func<Task> act = () => sut.ValidateRouteAccessAsync(route, "client-1");

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ValidateRouteAccessAsync_NullRoute_ThrowsArgumentNullException()
    {
        var sut = CreateSut();
        Func<Task> act = () => sut.ValidateRouteAccessAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("route");
    }

    [Fact(Skip = "RouteResolutionService caches routes for 60 s without re-checking IsActive on a cache hit, " +
                 "and there is no invalidation when a route is deactivated. Enable once the cache honours IsActive.")]
    public async Task ResolveRouteAsync_RouteDeactivatedAfterCaching_IsNoLongerResolved()
    {
        var route = BuildRoute(1, "Svc.Get", serviceId: 1);
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute> { route });
        var sut = CreateSut();
        await sut.ResolveRouteAsync("Svc", "Get");

        route.IsActive = false;
        _routes.Setup(r => r.GetActiveAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GatewayRoute>());
        Func<Task> act = () => sut.ResolveRouteAsync("Svc", "Get");

        await act.Should().ThrowAsync<RouteResolutionException>();
    }
}
