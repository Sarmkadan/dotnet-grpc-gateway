#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using DotNetGrpcGateway.Integration;
using FluentAssertions;
using Xunit;

namespace DotNetGrpcGateway.Tests;

public class WebhookServiceTests
{
    private const string Url = "https://hooks.example.test/notify";
    private static readonly object Payload = new { Event = "health", Status = "down" };

    [Fact]
    public async Task SendWebhookAsync_ServerErrorOnEveryAttempt_RetriesThreeTimes()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var sut = CreateSut(handler);

        var result = await sut.SendWebhookAsync(Url, Payload);

        handler.CallCount.Should().Be(3);
        result.Success.Should().BeFalse();
        result.StatusCode.Should().Be(500);
    }

    [Fact]
    public async Task SendWebhookAsync_ClientError_IsNotRetried()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
        var sut = CreateSut(handler);

        var result = await sut.SendWebhookAsync(Url, Payload);

        handler.CallCount.Should().Be(1);
        result.Success.Should().BeFalse();
        result.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task SendWebhookAsync_CallerCancels_PropagatesWithoutRetry()
    {
        using var callerCts = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, ct) =>
        {
            // Cancel the caller's token mid-request, then let the request observe it.
            callerCts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var logger = new FakeLogger<WebhookService>();
        var sut = new WebhookService(new HttpClient(handler), logger);

        Func<Task> act = () => sut.SendWebhookAsync(Url, Payload, callerCts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        handler.CallCount.Should().Be(1);
        logger.Entries.Should().NotContain(e => e.Message.Contains("timed out"));
    }

    [Fact]
    public async Task SendWebhookAsync_AttemptTimesOut_ReturnsRequestTimeoutResult()
    {
        // Simulates HttpClient reporting a per-attempt timeout without waiting for the 10 s limit:
        // the caller's token is not cancelled, so the service must treat this as a timeout and retry.
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("Simulated attempt timeout."));
        var sut = CreateSut(handler);

        var result = await sut.SendWebhookAsync(Url, Payload);

        handler.CallCount.Should().Be(3);
        result.Success.Should().BeFalse();
        result.Message.Should().Be("Request timeout");
    }

    [Fact]
    public async Task SendWebhookAsync_ConcurrentSends_RecordEveryDeliveryInHistory()
    {
        const int sendCount = 200;
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var sut = CreateSut(handler);

        var tasks = new List<Task>();
        for (var i = 0; i < sendCount; i++)
        {
            tasks.Add(Task.Run(() => sut.SendWebhookAsync(Url, Payload)));
            tasks.Add(Task.Run(() => sut.GetDeliveryHistoryAsync(Url)));
        }

        await Task.WhenAll(tasks);

        var history = await sut.GetDeliveryHistoryAsync(Url);
        history.Should().HaveCount(sendCount);
        history.Should().OnlyContain(d => d.Success && d.Url == Url);
    }

    private static WebhookService CreateSut(HttpMessageHandler handler)
    {
        return new WebhookService(new HttpClient(handler), new FakeLogger<WebhookService>());
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        private int _callCount;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public int CallCount => Volatile.Read(ref _callCount);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return await _responder(request, cancellationToken);
        }
    }
}
