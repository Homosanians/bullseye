using System.IO.Pipelines;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Two connected in-memory streams, <see cref="Left"/> and <see cref="Right"/>: what one writes the
/// other reads. Each direction is a <see cref="Pipe"/> that stops a writer at
/// <see cref="PauseBytes"/> not yet read, as a socket's buffers do, so a reader that does not read
/// holds up the writer. <see cref="Break"/> ends both directions at once, as a dropped connection does.
/// </summary>
internal sealed class DuplexPipe
{
    /// <summary>How much one direction holds unread before its writer waits.</summary>
    public const int PauseBytes = 64 * 1024;

    private readonly Pipe _toRight = new(new PipeOptions(pauseWriterThreshold: PauseBytes, resumeWriterThreshold: PauseBytes / 2));
    private readonly Pipe _toLeft = new(new PipeOptions(pauseWriterThreshold: PauseBytes, resumeWriterThreshold: PauseBytes / 2));

    public DuplexPipe()
    {
        Left = new End(_toLeft.Reader, _toRight.Writer);
        Right = new End(_toRight.Reader, _toLeft.Writer);
    }

    public Stream Left { get; }

    public Stream Right { get; }

    /// <summary>Completes once a write of <see cref="Left"/> is held up because <see cref="Right"/> does not read.</summary>
    public Task LeftHeld() => ((End)Left).WhenHeld().WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>Completes once a write of <see cref="Right"/> is held up because <see cref="Left"/> does not read.</summary>
    public Task RightHeld() => ((End)Right).WhenHeld().WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>Both directions end with an error, for both ends: a connection that broke.</summary>
    public void Break()
    {
        var broken = new IOException("The connection broke.");
        _toRight.Writer.Complete(broken);
        _toLeft.Writer.Complete(broken);
        _toRight.Reader.Complete(broken);
        _toLeft.Reader.Complete(broken);
    }

    private sealed class End(PipeReader reader, PipeWriter writer) : Stream
    {
        private readonly Stream _reading = reader.AsStream();
        private readonly Stream _writing = writer.AsStream();
        private readonly Lock _gate = new();
        private int _held;
        private TaskCompletionSource? _whenHeld;

        /// <summary>Completes once a write of this end is held up because the other end does not read: now, or the next one.</summary>
        public Task WhenHeld()
        {
            lock (_gate)
            {
                if (_held > 0)
                {
                    return Task.CompletedTask;
                }

                _whenHeld ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _whenHeld.Task;
            }
        }

        private ValueTask Watched(ValueTask write) => write.IsCompleted ? write : HeldAsync(write);

        private async ValueTask HeldAsync(ValueTask write)
        {
            lock (_gate)
            {
                _held++;
                _whenHeld?.TrySetResult();
                _whenHeld = null;
            }

            try
            {
                await write;
            }
            finally
            {
                lock (_gate)
                {
                    _held--;
                }
            }
        }

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => _reading.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _reading.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _reading.ReadAsync(buffer, offset, count, cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) => _writing.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => Watched(_writing.WriteAsync(buffer, cancellationToken));

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Watched(_writing.WriteAsync(buffer.AsMemory(offset, count), cancellationToken)).AsTask();

        public override void Flush() => _writing.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => Watched(new ValueTask(_writing.FlushAsync(cancellationToken))).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // As a socket's dispose does: a read or a write waiting on this end gives up at once.
                reader.CancelPendingRead();
                writer.CancelPendingFlush();
                _reading.Dispose();
                _writing.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
