#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotNetGrpcGateway.Domain;
using DotNetGrpcGateway.Infrastructure;

namespace DotNetGrpcGateway.Services;

/// <summary>
/// Service that wraps gRPC calls with circuit breaker protection.
/// Provides circuit breaker aware invocation methods for downstream services.
/// </summary>
public interface ICircuitBreakerService
{
    /// <summary>
    /// Invokes a unary gRPC method with circuit breaker protection.
    /// </summary>
    Task<T> InvokeWithCircuitBreakerAsync<T>(
        GrpcService service,
        string methodName,
        object request,
        CancellationToken cancellationToken = default) where T : class;

    /// <summary>
    /// Invokes a server-streaming gRPC method with circuit breaker protection.
    /// </summary>
    Task<Stream> InvokeStreamingWithCircuitBreakerAsync(
        GrpcService service,
        string methodName,
        object request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Invokes a unary gRPC method with circuit breaker protection and an explicit per-call deadline.
    /// </summary>
    /// <typeparam name="T">The expected response type.</typeparam>
    /// <param name="service">The target gRPC service.</param>
    /// <param name="methodName">The gRPC method name to invoke.</param>
    /// <param name="request">The request payload to serialize and send.</param>
    /// <param name="callTimeout">The upstream deadline for the call, or <see langword="null"/> to use the default of 30 seconds. Must be positive when specified.</param>
    /// <param name="cancellationToken">Token to cancel the call.</param>
    /// <returns>The deserialized response of type <typeparamref name="T"/>.</returns>
    /// <exception cref="DotNetGrpcGateway.Exceptions.TimeoutException">The upstream did not respond within <paramref name="callTimeout"/>; counted as a circuit breaker failure.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled by the caller; not counted as a circuit breaker failure.</exception>
    Task<T> InvokeWithCircuitBreakerAsync<T>(
        GrpcService service,
        string methodName,
        object request,
        TimeSpan? callTimeout,
        CancellationToken cancellationToken = default) where T : class;

    /// <summary>
    /// Invokes a server-streaming gRPC method with circuit breaker protection and an explicit deadline for response headers.
    /// </summary>
    /// <param name="service">The target gRPC service.</param>
    /// <param name="methodName">The gRPC method name to invoke.</param>
    /// <param name="request">The request payload.</param>
    /// <param name="callTimeout">The deadline for response headers, or <see langword="null"/> to use the default of 30 seconds. Must be positive when specified.</param>
    /// <param name="cancellationToken">Token to cancel the call.</param>
    /// <returns>A <see cref="Stream"/> for reading the server-streamed response.</returns>
    /// <exception cref="DotNetGrpcGateway.Exceptions.TimeoutException">The upstream did not return response headers within <paramref name="callTimeout"/>; counted as a circuit breaker failure.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled by the caller; not counted as a circuit breaker failure.</exception>
    Task<Stream> InvokeStreamingWithCircuitBreakerAsync(
        GrpcService service,
        string methodName,
        object request,
        TimeSpan? callTimeout,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Implementation of ICircuitBreakerService that integrates circuit breakers
/// with gRPC client invocations.
/// </summary>
public class CircuitBreakerService : ICircuitBreakerService
{
    private readonly IGrpcClientFactory _grpcClientFactory;
    private readonly ICircuitBreakerRegistry _circuitBreakerRegistry;
    private readonly ILogger<CircuitBreakerService> _logger;

    public CircuitBreakerService(
        IGrpcClientFactory grpcClientFactory,
        ICircuitBreakerRegistry circuitBreakerRegistry,
        ILogger<CircuitBreakerService> logger)
    {
        _grpcClientFactory = grpcClientFactory ?? throw new ArgumentNullException(nameof(grpcClientFactory));
        _circuitBreakerRegistry = circuitBreakerRegistry ?? throw new ArgumentNullException(nameof(circuitBreakerRegistry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public Task<T> InvokeWithCircuitBreakerAsync<T>(
        GrpcService service,
        string methodName,
        object request,
        CancellationToken cancellationToken = default) where T : class
        => InvokeWithCircuitBreakerAsync<T>(service, methodName, request, callTimeout: null, cancellationToken);

    /// <inheritdoc/>
    public async Task<T> InvokeWithCircuitBreakerAsync<T>(
        GrpcService service,
        string methodName,
        object request,
        TimeSpan? callTimeout,
        CancellationToken cancellationToken = default) where T : class
    {
        if (service is null)
        {
            throw new ArgumentNullException(nameof(service));
        }

        if (string.IsNullOrWhiteSpace(methodName))
        {
            throw new ArgumentException("Method name is required", nameof(methodName));
        }

        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var circuitBreaker = _circuitBreakerRegistry.GetOrCreate(service.Id);

        try
        {
            // Check if circuit allows the request
            if (!circuitBreaker.AllowRequest())
            {
                _logger.LogWarning(
                    "Circuit breaker OPEN for service {ServiceName} (ID: {ServiceId}) - request rejected",
                    service.Name,
                    service.Id);

                throw new HttpRequestException(
                    $"Service {service.Name} is currently unavailable due to circuit breaker protection");
            }

            // Circuit allows the request, invoke the service
            var result = await _grpcClientFactory.InvokeAsync<T>(service, methodName, request, callTimeout, cancellationToken);

            // Record success
            circuitBreaker.RecordSuccess();

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller abandoned the request; that says nothing about the upstream's health.
            throw;
        }
        catch (Exception ex)
        {
            // Record failure
            circuitBreaker.RecordFailure();

            _logger.LogError(
                ex,
                "Circuit breaker invocation failed for service {ServiceName} (ID: {ServiceId}) - {ErrorMessage}",
                service.Name,
                service.Id,
                ex.Message);

            throw;
        }
    }

    /// <inheritdoc/>
    public Task<Stream> InvokeStreamingWithCircuitBreakerAsync(
        GrpcService service,
        string methodName,
        object request,
        CancellationToken cancellationToken = default)
        => InvokeStreamingWithCircuitBreakerAsync(service, methodName, request, callTimeout: null, cancellationToken);

    /// <inheritdoc/>
    public async Task<Stream> InvokeStreamingWithCircuitBreakerAsync(
        GrpcService service,
        string methodName,
        object request,
        TimeSpan? callTimeout,
        CancellationToken cancellationToken = default)
    {
        if (service is null)
        {
            throw new ArgumentNullException(nameof(service));
        }

        if (string.IsNullOrWhiteSpace(methodName))
        {
            throw new ArgumentException("Method name is required", nameof(methodName));
        }

        var circuitBreaker = _circuitBreakerRegistry.GetOrCreate(service.Id);

        try
        {
            // Check if circuit allows the request
            if (!circuitBreaker.AllowRequest())
            {
                _logger.LogWarning(
                    "Circuit breaker OPEN for service {ServiceName} (ID: {ServiceId}) - request rejected",
                    service.Name,
                    service.Id);

                throw new HttpRequestException(
                    $"Service {service.Name} is currently unavailable due to circuit breaker protection");
            }

            // Circuit allows the request, invoke the service
            var stream = await _grpcClientFactory.InvokeStreamingAsync(service, methodName, request, callTimeout, cancellationToken);

            // Record success
            circuitBreaker.RecordSuccess();

            return stream;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller abandoned the request; that says nothing about the upstream's health.
            throw;
        }
        catch (Exception ex)
        {
            // Record failure
            circuitBreaker.RecordFailure();

            _logger.LogError(
                ex,
                "Circuit breaker streaming invocation failed for service {ServiceName} (ID: {ServiceId}) - {ErrorMessage}",
                service.Name,
                service.Id,
                ex.Message);

            throw;
        }
    }
}
