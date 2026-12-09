#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;

namespace DotNetGrpcGateway.Services;

/// <summary>
/// Source-generated, allocation-free log messages for service discovery and service registration.
/// </summary>
/// <remarks>
/// Refresh-cycle messages run on every health-check tick, so they use <c>LoggerMessage</c> to avoid
/// per-call template parsing and boxing. Event IDs are in the 2000–2099 range.
/// </remarks>
internal static partial class ServiceDiscoveryLog
{
    /// <summary>Logs the start of a service discovery refresh.</summary>
    [LoggerMessage(EventId = 2000, Level = LogLevel.Debug,
        Message = "Service discovery refresh started")]
    public static partial void DiscoveryRefreshStarted(ILogger logger);

    /// <summary>Logs the end of a service discovery refresh with per-status counts.</summary>
    [LoggerMessage(EventId = 2001, Level = LogLevel.Debug,
        Message = "Service discovery refresh completed. Total={TotalCount} Healthy={HealthyCount} Unhealthy={UnhealthyCount}")]
    public static partial void DiscoveryRefreshCompleted(
        ILogger logger, int totalCount, int healthyCount, int unhealthyCount);

    /// <summary>Logs the start of an active-service discovery.</summary>
    [LoggerMessage(EventId = 2002, Level = LogLevel.Debug,
        Message = "Active service discovery started")]
    public static partial void ActiveDiscoveryStarted(ILogger logger);

    /// <summary>Logs the number of active services found by discovery.</summary>
    [LoggerMessage(EventId = 2003, Level = LogLevel.Debug,
        Message = "Active service discovery completed. Active={ActiveCount}")]
    public static partial void ActiveDiscoveryCompleted(ILogger logger, int activeCount);

    /// <summary>Logs a service health status transition.</summary>
    [LoggerMessage(EventId = 2004, Level = LogLevel.Information,
        Message = "Service {ServiceName} health status updated to {Status}")]
    public static partial void HealthStatusUpdated(ILogger logger, string serviceName, string status);

    /// <summary>Logs a health check failure for a service whose name is known.</summary>
    [LoggerMessage(EventId = 2005, Level = LogLevel.Warning,
        Message = "Health check failed for service {ServiceName}: {Reason}")]
    public static partial void HealthCheckFailed(ILogger logger, string serviceName, string reason);

    /// <summary>Logs a service resolution failure. The service name is unavailable because the lookup failed.</summary>
    [LoggerMessage(EventId = 2006, Level = LogLevel.Warning,
        Message = "Service resolution failed for ServiceId={ServiceId}")]
    public static partial void ServiceResolutionFailed(ILogger logger, Exception? exception, int serviceId);

    /// <summary>Logs a service instance registration.</summary>
    [LoggerMessage(EventId = 2010, Level = LogLevel.Information,
        Message = "Service registered. Id={ServiceId} Name={ServiceName} Host={Host}")]
    public static partial void ServiceRegistered(ILogger logger, int serviceId, string serviceName, string host);

    /// <summary>Logs a service instance deregistration.</summary>
    [LoggerMessage(EventId = 2011, Level = LogLevel.Information,
        Message = "Service unregistered. Id={ServiceId} Name={ServiceName}")]
    public static partial void ServiceUnregistered(ILogger logger, int serviceId, string serviceName);
}
