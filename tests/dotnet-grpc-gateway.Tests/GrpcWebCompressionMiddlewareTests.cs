#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Buffers.Binary;
using System.IO.Compression;
using DotNetGrpcGateway.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DotNetGrpcGateway.Tests;

/// <summary>
/// Contains unit tests for <see cref="GrpcWebCompressionMiddleware"/>.
/// Frames are built by hand: a 1-byte flags field, a 4-byte big-endian length and the payload.
/// </summary>
public class GrpcWebCompressionMiddlewareTests
{
    private const int MaxFrameLength = 10 * 1024 * 1024;
    private const string GrpcEncodingHeader = "grpc-encoding";

    [Fact]
    public async Task InvokeAsync_SmallDataFrame_ForwardsUnchanged()
    {
        var frame = Frame(0x00, Repeat((byte)'a', 100));

        var (context, body) = await RunAsync(frame);

        body.Should().Equal(frame);
        context.Response.Headers.ContainsKey(GrpcEncodingHeader).Should().BeFalse();
    }

    [Fact]
    public async Task InvokeAsync_LargeDataFrame_IsGzippedWithFlagAndCorrectLength()
    {
        var payload = Repeat((byte)'a', 4096);
        var frame = Frame(0x00, payload);

        var (context, body) = await RunAsync(frame);

        body[0].Should().Be(0x01);
        var declaredLength = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(1));
        declaredLength.Should().Be(body.Length - 5);
        Gunzip(body[5..]).Should().Equal(payload);
        context.Response.Headers[GrpcEncodingHeader].ToString().Should().Be("gzip");
    }

    [Fact]
    public async Task InvokeAsync_TrailerFrame_IsForwardedUnchanged()
    {
        var frame = Frame(0x80, Repeat((byte)'x', 512));

        var (_, body) = await RunAsync(frame);

        body.Should().Equal(frame);
    }

    [Fact]
    public async Task InvokeAsync_AlreadyCompressedFrame_IsNotCompressedAgain()
    {
        var frame = Frame(0x01, Repeat((byte)'z', 1024));

        var (context, body) = await RunAsync(frame);

        body.Should().Equal(frame);
        context.Response.Headers.ContainsKey(GrpcEncodingHeader).Should().BeFalse();
    }

    [Fact]
    public async Task InvokeAsync_GrpcWebTextContentType_BypassesCompression()
    {
        var frame = Frame(0x00, Repeat((byte)'a', 4096));

        var (context, body) = await RunAsync(frame, "application/grpc-web-text+proto");

        body.Should().Equal(frame);
        context.Response.Headers.ContainsKey(GrpcEncodingHeader).Should().BeFalse();
    }

    [Theory]
    [InlineData(MaxFrameLength + 1)]
    [InlineData(int.MaxValue)]
    [InlineData(-1)]
    public async Task InvokeAsync_OversizedOrNegativeLength_ForwardsRemainderUnchanged(int declaredLength)
    {
        var raw = new byte[5 + 16];
        raw[0] = 0x00;
        BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(1), declaredLength);
        Array.Fill(raw, (byte)'q', 5, 16);

        var (context, body) = await RunAsync(raw);

        body.Should().Equal(raw);
        context.Response.Headers.ContainsKey(GrpcEncodingHeader).Should().BeFalse();
    }

    [Fact]
    public async Task InvokeAsync_TruncatedFrame_ForwardsReceivedBytesWithoutPadding()
    {
        var raw = new byte[5 + 300];
        raw[0] = 0x00;
        BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(1), 1000);
        Array.Fill(raw, (byte)'t', 5, 300);

        var (_, body) = await RunAsync(raw);

        body.Should().Equal(raw);
    }

    private static async Task<(DefaultHttpContext Context, byte[] Body)> RunAsync(
        byte[] upstreamBody,
        string contentType = "application/grpc-web+proto")
    {
        var sut = new GrpcWebCompressionMiddleware(
            ctx => ctx.Response.Body.WriteAsync(upstreamBody, 0, upstreamBody.Length),
            NullLogger<GrpcWebCompressionMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.ContentType = contentType;
        context.Request.Headers["grpc-accept-encoding"] = "gzip";
        var client = new MemoryStream();
        context.Response.Body = client;

        await sut.InvokeAsync(context);

        return (context, client.ToArray());
    }

    private static byte[] Frame(byte flags, byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        frame[0] = flags;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), payload.Length);
        payload.CopyTo(frame, 5);
        return frame;
    }

    private static byte[] Repeat(byte value, int count)
    {
        var result = new byte[count];
        Array.Fill(result, value);
        return result;
    }

    private static byte[] Gunzip(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
