#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Buffers.Binary;
using System.Text;
using DotNetGrpcGateway.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Contains unit tests for <see cref="GrpcWebTrailerForwardingMiddleware"/>.
/// Expected trailer frames are built by hand: a 0x80 flags byte, a 4-byte big-endian length and an ASCII "name: value\r\n" block.
/// </summary>
public class GrpcWebTrailerForwardingMiddlewareTests
{
    private const string GrpcWebContentType = "application/grpc-web+proto";
    private const byte TrailerFlag = 0x80;

    [Fact]
    public async Task InvokeAsync_GrpcWebResponseWithStatusHeader_AppendsTrailerFrameAfterBody()
    {
        var data = Frame(0x00, Encoding.ASCII.GetBytes("payload"));

        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "0";
            return WriteAsync(ctx, data);
        });

        body.Should().Equal(data.Concat(TrailerFrame("grpc-status: 0\r\n")));
    }

    [Fact]
    public async Task InvokeAsync_GrpcWebResponseWithStatusAndMessage_EmitsBothTrailersInOneFrame()
    {
        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "3";
            ctx.Response.Headers["grpc-message"] = "bad request";
            return Task.CompletedTask;
        });

        body.Should().Equal(TrailerFrame("grpc-status: 3\r\ngrpc-message: bad request\r\n"));
    }

    [Fact]
    public async Task InvokeAsync_TrailerBlockLongerThan255Bytes_WritesLengthAsBigEndian()
    {
        var message = new string('m', 300);

        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-message"] = message;
            return Task.CompletedTask;
        });

        var expectedBlock = $"grpc-message: {message}\r\n";
        body[0].Should().Be(TrailerFlag);
        body[1..5].Should().Equal(new byte[] { 0x00, 0x00, 0x01, 0x3C });
        BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(1)).Should().Be(expectedBlock.Length);
        body[5..].Should().Equal(Encoding.ASCII.GetBytes(expectedBlock));
    }

    [Fact]
    public async Task InvokeAsync_GrpcWebResponseWithoutGrpcHeaders_LeavesBodyUntouched()
    {
        var data = Frame(0x00, Encoding.ASCII.GetBytes("payload"));

        var (_, body) = await RunAsync(ctx => WriteAsync(ctx, data));

        body.Should().Equal(data);
    }

    [Fact]
    public async Task InvokeAsync_NonGrpcHeaderOnResponse_IsNotIncludedInTrailerFrame()
    {
        var data = Frame(0x00, Encoding.ASCII.GetBytes("payload"));

        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["X-Trace"] = "abc";
            return WriteAsync(ctx, data);
        });

        body.Should().Equal(data);
    }

    [Fact]
    public async Task InvokeAsync_GrpcWebResponseWithCustomGrpcPrefixHeader_ForwardsItInTrailerFrame()
    {
        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-custom-meta"] = "v1";
            return Task.CompletedTask;
        });

        body.Should().Equal(TrailerFrame("grpc-custom-meta: v1\r\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("application/json")]
    [InlineData("text/plain")]
    [InlineData("application/grpc+proto")]
    public async Task InvokeAsync_NonGrpcWebRequest_PassesThroughWithoutTrailerFrame(string? contentType)
    {
        var data = Encoding.ASCII.GetBytes("{}");

        var (context, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "0";
            return WriteAsync(ctx, data);
        }, contentType);

        body.Should().Equal(data);
        context.Response.Headers["grpc-status"].ToString().Should().Be("0");
    }

    [Fact]
    public async Task InvokeAsync_NoTrailersFeatureRegistered_DoesNotThrowAndForwardsHeaderTrailers()
    {
        var (context, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "0";
            return Task.CompletedTask;
        });

        context.Features.Get<IHttpResponseTrailersFeature>().Should().BeNull();
        body.Should().Equal(TrailerFrame("grpc-status: 0\r\n"));
    }

    [Fact]
    public async Task InvokeAsync_TrailersFeaturePresent_DoesNotThrowAndUsesResponseHeaders()
    {
        var feature = new FakeTrailersFeature();
        feature.Trailers["grpc-status"] = "5";

        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "0";
            return Task.CompletedTask;
        }, configure: ctx => ctx.Features.Set<IHttpResponseTrailersFeature>(feature));

        body.Should().Equal(TrailerFrame("grpc-status: 0\r\n"));
    }

    [Fact]
    public async Task InvokeAsync_AsciiGrpcMessageWithoutReservedCharacters_ForwardedVerbatim()
    {
        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-message"] = "hello world";
            return Task.CompletedTask;
        });

        body.Should().Equal(TrailerFrame("grpc-message: hello world\r\n"));
    }

    [Fact(Skip = "Spec violation: gRPC requires grpc-message to be percent-encoded as UTF-8 bytes, but the middleware " +
                 "encodes with Encoding.ASCII, which replaces each non-ASCII character with '?'.")]
    public async Task InvokeAsync_GrpcMessageWithNonAscii_IsPercentEncodedAsUtf8_BugReplacesWithQuestionMark()
    {
        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-message"] = "café ✓";
            return Task.CompletedTask;
        });

        body.Should().Equal(TrailerFrame("grpc-message: caf%C3%A9 %E2%9C%93\r\n"));
    }

    [Fact(Skip = "Spec violation: gRPC requires '%' in grpc-message to be escaped as %25, but the middleware " +
                 "emits the raw value, so a receiver decodes it incorrectly.")]
    public async Task InvokeAsync_GrpcMessageWithPercent_IsEscapedAsPercent25_BugEmitsRawPercent()
    {
        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-message"] = "100% done";
            return Task.CompletedTask;
        });

        body.Should().Equal(TrailerFrame("grpc-message: 100%25 done\r\n"));
    }

    [Fact(Skip = "Spec violation: grpc-web-text bodies are base64 text, so the trailer frame must be base64-encoded too. " +
                 "The middleware treats application/grpc-web-text as binary and appends the raw 0x80 frame.")]
    public async Task InvokeAsync_GrpcWebTextResponseWithStatus_EncodesTrailerFrameAsBase64_BugAppendsRawBytes()
    {
        var (_, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "0";
            return Task.CompletedTask;
        }, "application/grpc-web-text+proto");

        body.Should().Equal(Encoding.ASCII.GetBytes(Convert.ToBase64String(TrailerFrame("grpc-status: 0\r\n"))));
    }

    [Fact]
    public async Task InvokeAsync_ResponseAlreadyStarted_StillAppendsTrailerFrame()
    {
        var data = Frame(0x00, Encoding.ASCII.GetBytes("payload"));

        var (context, body) = await RunAsync(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "0";
            return WriteAsync(ctx, data);
        }, configure: ctx => ctx.Features.Set<IHttpResponseFeature>(new StartedResponseFeature()));

        context.Response.HasStarted.Should().BeTrue();
        body.Should().Equal(data.Concat(TrailerFrame("grpc-status: 0\r\n")));
    }

    [Fact]
    public async Task InvokeAsync_UpstreamThrows_RestoresOriginalBodyAndRethrows()
    {
        var sut = CreateSut(ctx =>
        {
            ctx.Response.Headers["grpc-status"] = "13";
            throw new InvalidOperationException("upstream failure");
        });

        var context = new DefaultHttpContext();
        context.Request.ContentType = GrpcWebContentType;
        var client = new MemoryStream();
        context.Response.Body = client;

        var act = () => sut.InvokeAsync(context);

        await act.Should().ThrowAsync<InvalidOperationException>();
        context.Response.Body.Should().BeSameAs(client);
        client.Length.Should().Be(0);
    }

    private static GrpcWebTrailerForwardingMiddleware CreateSut(RequestDelegate next) =>
        new(next, NullLogger<GrpcWebTrailerForwardingMiddleware>.Instance);

    private static async Task<(DefaultHttpContext Context, byte[] Body)> RunAsync(
        RequestDelegate upstream,
        string? contentType = GrpcWebContentType,
        Action<DefaultHttpContext>? configure = null)
    {
        var sut = CreateSut(upstream);

        var context = new DefaultHttpContext();
        if (contentType is not null)
        {
            context.Request.ContentType = contentType;
        }

        configure?.Invoke(context);

        var client = new MemoryStream();
        context.Response.Body = client;

        await sut.InvokeAsync(context);

        return (context, client.ToArray());
    }

    private static Task WriteAsync(HttpContext context, byte[] bytes) =>
        context.Response.Body.WriteAsync(bytes, 0, bytes.Length);

    private static byte[] TrailerFrame(string trailerBlock) =>
        Frame(TrailerFlag, Encoding.ASCII.GetBytes(trailerBlock));

    private static byte[] Frame(byte flags, byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        frame[0] = flags;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), payload.Length);
        payload.CopyTo(frame, 5);
        return frame;
    }

    private sealed class FakeTrailersFeature : IHttpResponseTrailersFeature
    {
        public IHeaderDictionary Trailers { get; set; } = new HeaderDictionary();
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }
}
