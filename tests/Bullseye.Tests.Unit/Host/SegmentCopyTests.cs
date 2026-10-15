using Bullseye.Media.Host;
using Microsoft.AspNetCore.Http;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core's copy of a segment file, on its own: what it does once its client has gone, in the
/// state Kestrel leaves behind (a request that is aborted, and a response body whose writes finish without
/// a word). Nothing here waits on a clock: the read in flight is held until the test lets it go.
/// </summary>
public sealed class SegmentCopyTests
{
    [Fact]
    public async Task Once_the_client_has_gone_no_further_read_of_the_file_is_started_even_when_writes_still_succeed()
    {
        using var aborted = new CancellationTokenSource();
        var file = new HeldFile(length: 16L * 1024 * 1024, holdAtRead: 2);
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Response.Body = new SilentBody();

        Task serving = MediaEndpoints.ServeAsync(context, file, open: false, metrics: null, _ => { });

        // The second read is in flight when the client goes; then it answers, and its write "succeeds".
        await file.Held.WaitAsync(TimeSpan.FromSeconds(30));
        await aborted.CancelAsync();
        file.Release();
        await serving.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, file.Reads);
    }

    /// <summary>A file of zeros; the read numbered <c>holdAtRead</c> waits for <see cref="Release"/>. Reads answer whatever token they get.</summary>
    private sealed class HeldFile(long length, int holdAtRead) : Stream
    {
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _position;
        private int _reads;

        public Task Held => _held.Task;

        public int Reads => Volatile.Read(ref _reads);

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public void Release() => _release.TrySetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == holdAtRead)
            {
                _held.TrySetResult();
                await _release.Task;
            }

            int n = (int)Math.Min(buffer.Length, length - _position);
            buffer.Span[..n].Clear();
            _position += n;
            return n;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => _position = origin == SeekOrigin.Begin ? offset : _position + offset;

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A response body whose client has gone: every write finishes and goes nowhere, whatever the token says.</summary>
    private sealed class SilentBody : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public override void Write(byte[] buffer, int offset, int count)
        {
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
