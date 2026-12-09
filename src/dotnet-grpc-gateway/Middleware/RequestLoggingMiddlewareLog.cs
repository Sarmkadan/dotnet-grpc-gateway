#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;

namespace DotNetGrpcGateway.Middleware;

/// <summary>
/// Source-generated, allocation-free log messages for <see cref="RequestLoggingMiddleware"/>.
/// </summary>
/// <remarks>
/// Message templates are compile-time constants; call sites never build strings.
/// Event IDs are in the 1000–1099 range reserved for this middleware.
/// </remarks>
internal static partial class RequestLoggingMiddlewareLog
{
    /// <summary>Logs the start of a gRPC-Web request.</summary>
    [LoggerMessage(EventId = 1000, Level = LogLevel.Debug,
        Message = "gRPC request started. Method={GrpcMethod} Path={Path}")]
    public static partial void RequestStarted(ILogger logger, string grpcMethod, string path);

    /// <summary>Logs completion at the <c>Minimal</c> verbosity level.</summary>
    [LoggerMessage(EventId = 1001,
        Message = "[{Timestamp}] gRPC {GrpcMethod} {Status} {ElapsedMs}ms")]
    public static partial void RequestCompletedMinimal(
        ILogger logger, LogLevel level, string timestamp, string grpcMethod, int status, long elapsedMs);

    /// <summary>Logs completion at the <c>Normal</c> verbosity level.</summary>
    [LoggerMessage(EventId = 1002,
        Message = "[{Timestamp}] gRPC {GrpcMethod} upstream={Upstream} {Status} {ElapsedMs}ms {@RequestHeaders}")]
    public static partial void RequestCompletedNormal(
        ILogger logger, LogLevel level, string timestamp, string grpcMethod, string upstream,
        int status, long elapsedMs, object requestHeaders);

    /// <summary>Logs completion at the <c>Verbose</c> verbosity level.</summary>
    [LoggerMessage(EventId = 1003,
        Message = "[{Timestamp}] gRPC {GrpcMethod} upstream={Upstream} {Status} {ElapsedMs}ms " +
                  "req_bytes={RequestBytes} res_bytes={ResponseBytes} {@RequestHeaders}")]
    public static partial void RequestCompletedVerbose(
        ILogger logger, LogLevel level, string timestamp, string grpcMethod, string upstream,
        int status, long elapsedMs, long requestBytes, long responseBytes, object requestHeaders);

    /// <summary>Logs an unhandled exception thrown while processing a request.</summary>
    [LoggerMessage(EventId = 1004, Level = LogLevel.Error,
        Message = "Unhandled exception. Method={GrpcMethod} Path={Path} Duration={ElapsedMs}ms")]
    public static partial void RequestFailed(
        ILogger logger, Exception exception, string grpcMethod, string path, long elapsedMs);
}
