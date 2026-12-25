using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The model library's download source in a test: nothing reaches the network. It counts every request and answers the
/// bytes a test gave for an address, or 404.
/// </summary>
internal sealed class ModelSourceStub : HttpMessageHandler
{
    private readonly ConcurrentQueue<Uri> _asked = new();

    /// <summary>The bytes each address answers.</summary>
    public ConcurrentDictionary<Uri, byte[]> Files { get; } = new();

    /// <summary>Addresses that send these bytes, then nothing more until the download is stopped.</summary>
    public ConcurrentDictionary<Uri, byte[]> Holding { get; } = new();

    /// <summary>Addresses that answer as a web page.</summary>
    public HashSet<Uri> Pages { get; } = [];

    /// <summary>The size an address says its file has, whatever it sends.</summary>
    public ConcurrentDictionary<Uri, long> Sizes { get; } = new();

    /// <summary>Addresses that take the request and never answer it.</summary>
    public HashSet<Uri> Silent { get; } = [];

    /// <summary>Every address asked for, in order.</summary>
    public IReadOnlyList<Uri> Asked => [.. _asked];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _asked.Enqueue(request.RequestUri!);
        if (Silent.Contains(request.RequestUri!))
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        HttpResponseMessage response = Holding.TryGetValue(request.RequestUri!, out byte[]? first)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HoldingStream(first)) }
            : Files.TryGetValue(request.RequestUri!, out byte[]? bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        if (Pages.Contains(request.RequestUri!))
        {
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
        }

        if (Sizes.TryGetValue(request.RequestUri!, out long size))
        {
            response.Content.Headers.ContentLength = size;
        }

        response.RequestMessage = request;
        return response;
    }

    /// <summary>Gives its bytes, then waits until the reader gives up.</summary>
    private sealed class HoldingStream(byte[] first) : Stream
    {
        private bool _given;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_given)
            {
                _given = true;
                first.CopyTo(buffer);
                return first.Length;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
