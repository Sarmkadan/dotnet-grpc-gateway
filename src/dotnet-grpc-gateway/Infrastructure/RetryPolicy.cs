#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace DotNetGrpcGateway.Infrastructure;

/// <summary>
/// Default <see cref="IRetryPolicy"/> implementation that retries transient failures with
/// exponential backoff and jitter, bounded by a maximum attempt count and total timeout.
/// </summary>
public class RetryPolicy : IRetryPolicy
{
    private readonly RetryPolicyOptions _options;
    private readonly ITransientExceptionClassifier _classifier;
    private readonly ILogger<RetryPolicy> _logger;

    /// <summary>gRFC A6 trailer carrying the server-requested delay, in milliseconds, before the next attempt.</summary>
    private const string RetryPushbackMetadataKey = "grpc-retry-pushback-ms";

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryPolicy"/> class.
    /// </summary>
    /// <param name="options">Retry configuration; when null, defaults are used.</param>
    /// <param name="classifier">Classifier used to decide whether an exception is retryable.</param>
    /// <param name="logger">Logger used to record retry attempts.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="classifier"/> or <paramref name="logger"/> is null.</exception>
    public RetryPolicy(
        RetryPolicyOptions? options,
        ITransientExceptionClassifier classifier,
        ILogger<RetryPolicy> logger)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options ?? new RetryPolicyOptions();
        _classifier = classifier;
        _logger = logger;
    }

    /// <summary>
    /// Executes an operation that returns a value, retrying transient failures according to
    /// the configured retry policy.
    /// </summary>
    /// <typeparam name="T">The type of value returned by the operation.</typeparam>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="operationName">The name used to identify the operation in diagnostic messages.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the operation.</param>
    /// <returns>The value returned by the successfully completed operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="operationName"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested or the total retry timeout is exceeded.
    /// </exception>
    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(operationName);
        ArgumentException.ThrowIfNullOrEmpty(operationName);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.TotalTimeout);

        var attempt = 0;

        while (true)
        {
            attempt++;

            try
            {
                return await operation(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ShouldRetry(ex, attempt))
            {
                await DelayBeforeRetryAsync(operationName, attempt, ex, cancellationToken, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested is false && timeoutCts.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    $"Operation '{operationName}' exceeded the total retry timeout of {_options.TotalTimeout} after {attempt} attempt(s).",
                    timeoutCts.Token);
            }
        }
    }

    /// <summary>
    /// Executes an operation, retrying transient failures according to the configured retry policy.
    /// </summary>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="operationName">The name used to identify the operation in diagnostic messages.</param>
    /// <param name="cancellationToken">A token that can be used to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="operation"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="operationName"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested or the total retry timeout is exceeded.
    /// </exception>
    public async Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        string operationName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(operationName);
        ArgumentException.ThrowIfNullOrEmpty(operationName);

        await ExecuteAsync<object?>(async token =>
        {
            await operation(token).ConfigureAwait(false);
            return null;
        }, operationName, cancellationToken).ConfigureAwait(false);
    }

    private bool ShouldRetry(Exception exception, int attempt) =>
        attempt < _options.MaxAttempts
        && _classifier.IsTransient(exception)
        && GetServerPushbackMs(exception) is not < 0;

    private async Task DelayBeforeRetryAsync(
        string operationName,
        int attempt,
        Exception exception,
        CancellationToken callerToken,
        CancellationToken timeoutToken)
    {
        var delay = GetRetryDelay(attempt, exception);

        _logger.LogWarning(
            exception,
            "Transient failure on attempt {Attempt}/{MaxAttempts} for '{OperationName}'. Retrying in {DelayMs}ms.",
            attempt,
            _options.MaxAttempts,
            operationName,
            delay.TotalMilliseconds);

        try
        {
            await Task.Delay(delay, timeoutToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                $"Operation '{operationName}' exceeded the total retry timeout of {_options.TotalTimeout} while waiting to retry.",
                timeoutToken);
        }
    }

    private TimeSpan GetRetryDelay(int attempt, Exception exception)
    {
        var pushbackMs = GetServerPushbackMs(exception);
        if (pushbackMs is null)
            return ComputeDelayWithJitter(attempt);

        // Server-provided pushback is used as-is (no jitter), bounded by MaxDelay.
        var cappedMs = Math.Min(pushbackMs.Value, _options.MaxDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(cappedMs);
    }

    /// <summary>
    /// Reads the <c>grpc-retry-pushback-ms</c> trailer from an <see cref="RpcException"/>.
    /// </summary>
    /// <returns>
    /// The requested delay in milliseconds (negative means do not retry), or <see langword="null"/>
    /// when the exception is not an <see cref="RpcException"/>, the trailer is absent, or its value is not an integer.
    /// </returns>
    private static double? GetServerPushbackMs(Exception exception)
    {
        if (exception is not RpcException rpc)
            return null;

        var entry = rpc.Trailers?.Get(RetryPushbackMetadataKey);
        if (entry is null)
            return null;

        return long.TryParse(entry.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ms)
            ? ms
            : null;
    }

    private TimeSpan ComputeDelayWithJitter(int attempt)
    {
        var exponentialMs = _options.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
        var cappedMs = Math.Min(exponentialMs, _options.MaxDelay.TotalMilliseconds);

        var jitterRange = cappedMs * _options.JitterFactor;
        var jitterMs = (Random.Shared.NextDouble() * 2.0 - 1.0) * jitterRange;

        var finalMs = Math.Max(0, cappedMs + jitterMs);
        return TimeSpan.FromMilliseconds(finalMs);
    }
}
