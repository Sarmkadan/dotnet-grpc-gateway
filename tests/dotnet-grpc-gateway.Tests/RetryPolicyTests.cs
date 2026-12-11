#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Moq;
using DotNetGrpcGateway.Infrastructure;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Tests for the <see cref="RetryPolicy"/> class.
/// </summary>
public class RetryPolicyTests
{
    private const string PushbackKey = "grpc-retry-pushback-ms";

    [Fact]
    public async Task ExecuteAsync_CallerCancelledDuringDelay_ThrowsCancellationWithoutTimeoutMessage()
    {
        var (sut, _) = CreateSut(CreateOptions(baseDelay: TimeSpan.FromMinutes(1)));
        using var callerCts = new CancellationTokenSource();
        var attempts = 0;

        var run = sut.ExecuteAsync<int>(_ =>
        {
            attempts++;
            return Task.FromException<int>(new TransientPersistenceException("deadlock"));
        }, "op", callerCts.Token);

        callerCts.CancelAfter(TimeSpan.FromMilliseconds(50));

        Func<Task> act = () => run;

        var ex = await act.Should().ThrowAsync<OperationCanceledException>();
        ex.Which.Message.Should().NotContain("retry timeout");
        ex.Which.CancellationToken.IsCancellationRequested.Should().BeTrue();
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_TotalTimeoutDuringDelay_ThrowsTotalRetryTimeoutMessage()
    {
        var (sut, _) = CreateSut(CreateOptions(
            baseDelay: TimeSpan.FromMinutes(1),
            totalTimeout: TimeSpan.FromMilliseconds(100)));

        var run = sut.ExecuteAsync<int>(_ =>
            Task.FromException<int>(new TransientPersistenceException("deadlock")), "op");

        Func<Task> act = () => run;

        var ex = await act.Should().ThrowAsync<OperationCanceledException>();
        ex.Which.Message.Should().Contain("exceeded the total retry timeout")
            .And.Contain("while waiting to retry");
    }

    [Fact]
    public async Task ExecuteAsync_ServerPushbackPresent_WaitsForPushbackInsteadOfBackoff()
    {
        var (sut, logger) = CreateSut(CreateOptions(baseDelay: TimeSpan.FromSeconds(10)));
        var attempts = 0;

        var result = await sut.ExecuteAsync(_ =>
        {
            attempts++;
            return attempts == 1
                ? Task.FromException<int>(CreateRpcException("42"))
                : Task.FromResult(7);
        }, "op");

        result.Should().Be(7);
        attempts.Should().Be(2);
        var retryLog = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        ((double)retryLog.Properties["DelayMs"]!).Should().Be(42d);
    }

    [Fact]
    public async Task ExecuteAsync_ServerPushbackAboveMaxDelay_CapsDelayAtMaxDelay()
    {
        var (sut, logger) = CreateSut(CreateOptions(maxDelay: TimeSpan.FromMilliseconds(50)));
        var attempts = 0;

        await sut.ExecuteAsync(_ =>
        {
            attempts++;
            return attempts == 1
                ? Task.FromException<int>(CreateRpcException("60000"))
                : Task.FromResult(1);
        }, "op");

        var retryLog = logger.Entries.Single(e => e.Level == LogLevel.Warning);
        ((double)retryLog.Properties["DelayMs"]!).Should().Be(50d);
    }

    [Fact]
    public async Task ExecuteAsync_NegativeServerPushback_StopsRetrying()
    {
        var (sut, logger) = CreateSut(CreateOptions(maxAttempts: 5));
        var attempts = 0;

        var run = sut.ExecuteAsync<int>(_ =>
        {
            attempts++;
            return Task.FromException<int>(CreateRpcException("-1"));
        }, "op");

        Func<Task> act = () => run;

        await act.Should().ThrowAsync<RpcException>();
        attempts.Should().Be(1);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_TransientFailuresAlways_StopsAtMaxAttempts()
    {
        var (sut, logger) = CreateSut(CreateOptions(maxAttempts: 3));
        var attempts = 0;

        var run = sut.ExecuteAsync<int>(_ =>
        {
            attempts++;
            return Task.FromException<int>(new TransientPersistenceException("deadlock"));
        }, "op");

        Func<Task> act = () => run;

        await act.Should().ThrowAsync<TransientPersistenceException>();
        attempts.Should().Be(3);
        logger.Entries.Count(e => e.Level == LogLevel.Warning).Should().Be(2);
    }

    private static RetryPolicyOptions CreateOptions(
        int maxAttempts = 3,
        TimeSpan? baseDelay = null,
        TimeSpan? maxDelay = null,
        TimeSpan? totalTimeout = null)
    {
        return new RetryPolicyOptions
        {
            MaxAttempts = maxAttempts,
            BaseDelay = baseDelay ?? TimeSpan.FromMilliseconds(1),
            MaxDelay = maxDelay ?? TimeSpan.FromSeconds(5),
            TotalTimeout = totalTimeout ?? TimeSpan.FromSeconds(10),
            JitterFactor = 0.0,
        };
    }

    private static RpcException CreateRpcException(string pushbackMs)
    {
        var trailers = new Metadata { { PushbackKey, pushbackMs } };
        return new RpcException(new Status(StatusCode.Unavailable, "upstream unavailable"), trailers);
    }

    private static (RetryPolicy Sut, FakeLogger<RetryPolicy> Logger) CreateSut(RetryPolicyOptions options)
    {
        // Every failure is classified as transient so the tests exercise retry flow, not classification.
        var classifier = new Mock<ITransientExceptionClassifier>();
        classifier.Setup(c => c.IsTransient(It.IsAny<Exception>())).Returns(true);

        var logger = new FakeLogger<RetryPolicy>();
        return (new RetryPolicy(options, classifier.Object, logger), logger);
    }
}
