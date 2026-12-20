using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Bullseye.Diagnostics;

/// <summary>
/// Appends log lines to <c>&lt;source&gt;.jsonl</c> in a directory from one background
/// thread, so a caller never waits on the disk. A full queue drops the newest lines and
/// counts them; the next write after it says how many in a line of its own. At
/// <c>fileBytes</c> the file rotates: <c>&lt;source&gt;.jsonl</c> becomes
/// <c>&lt;source&gt;.1.jsonl</c> and so on, and only the exact name
/// <c>&lt;source&gt;.{files-1}.jsonl</c> is ever deleted. While the disk refuses a write
/// the writer keeps the line and tries again; it never creates the directory again once
/// it has gone.
/// </summary>
public sealed class JsonLinesFileWriter : IAsyncDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(5);

    private readonly string _directory;
    private readonly string _source;
    private readonly TimeProvider _time;
    private readonly long _fileBytes;
    private readonly int _files;
    private readonly Channel<string> _queue;
    private readonly ManualResetEventSlim _stopping = new();
    private readonly Task _run;
    private byte[] _buffer = new byte[1024];
    private long _pending;
    private long _dropped;
    private long _unreported;
    private int _disposed;

    public JsonLinesFileWriter(string directory, string source, TimeProvider time, long fileBytes = 10 * 1024 * 1024, int files = 5, int queueLines = 8192)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThan(fileBytes, 1);
        // One file would make rotation delete the live file itself; the rule deletes only <source>.{files-1}.jsonl.
        ArgumentOutOfRangeException.ThrowIfLessThan(files, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(queueLines, 1);
        if (source.IndexOfAny(['/', '\\']) >= 0 || source is "." or "..")
        {
            throw new ArgumentException("A source is a file name, not a path.", nameof(source));
        }

        _directory = directory;
        _source = source;
        _time = time;
        _fileBytes = fileBytes;
        _files = files;
        // Wait mode with TryWrite never waits: a full queue makes TryWrite return false,
        // which is the drop this writer counts.
        _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(queueLines)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception e) when (IsDiskFailure(e))
        {
            // The writer keeps trying; lines wait in the queue or are counted as dropped.
        }

        _run = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Lines dropped so far because the queue was full.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Queues a line, without its newline. Never blocks and never throws.</summary>
    public void Enqueue(string line)
    {
        if (line is null)
        {
            return;
        }

        Interlocked.Increment(ref _pending);
        if (_queue.Writer.TryWrite(line))
        {
            return;
        }

        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dropped);
        Interlocked.Increment(ref _unreported);
    }

    /// <summary>Waits up to <paramref name="wait"/> for every queued line to reach the file. Best effort, for the crash path.</summary>
    public void Flush(TimeSpan wait)
    {
        long deadline = Environment.TickCount64 + (long)wait.TotalMilliseconds;
        while (Interlocked.Read(ref _pending) > 0 && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(5);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _queue.Writer.TryComplete();
        try
        {
            await _run.WaitAsync(DisposeWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A disk that still refuses: stop retrying and let the queued lines go.
            _stopping.Set();
            await _run.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The writer catches its own failures; should one still escape, disposing does not rethrow it.
        }

        _stopping.Dispose();
    }

    private static bool IsDiskFailure(Exception e) => e is IOException or UnauthorizedAccessException;

    private void Run()
    {
        string? held = null;
        while (true)
        {
            if (held is null && !_queue.Reader.TryRead(out held))
            {
                if (!_queue.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
                {
                    return;
                }

                continue;
            }

            held = WriteBatch(held);
            if (held is null)
            {
                continue;
            }

            if (_stopping.Wait(RetryDelay))
            {
                Interlocked.Decrement(ref _pending);
                while (_queue.Reader.TryRead(out _))
                {
                    Interlocked.Decrement(ref _pending);
                }

                return;
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="first"/> and whatever else is queued, then the dropped-lines
    /// line if drops are unreported. Returns null when done, or the line the disk refused.
    /// </summary>
    private string? WriteBatch(string first)
    {
        FileStream? stream = null;
        string? line = first;
        long written = 0;
        try
        {
            stream = Open();
            while (line is not null)
            {
                stream = Append(stream, line);
                written++;
                line = _queue.Reader.TryRead(out string? next) ? next : null;
            }

            long unreported = Interlocked.Exchange(ref _unreported, 0);
            if (unreported > 0)
            {
                try
                {
                    stream = Append(stream, DroppedLine(unreported));
                }
                catch
                {
                    Interlocked.Add(ref _unreported, unreported);
                    throw;
                }
            }

            return null;
        }
        catch (Exception e) when (IsDiskFailure(e))
        {
            return line;
        }
        catch (Exception)
        {
            // Not the disk, so trying the same line again would fail the same way: the
            // writer drops it, counts it, and carries on rather than stop logging.
            if (line is not null)
            {
                Interlocked.Decrement(ref _pending);
                Interlocked.Increment(ref _dropped);
                Interlocked.Increment(ref _unreported);
            }

            return null;
        }
        finally
        {
            try
            {
                stream?.Dispose();
            }
            catch (Exception e) when (IsDiskFailure(e))
            {
                // Unbuffered: nothing is left to flush.
            }

            Interlocked.Add(ref _pending, -written);
        }
    }

    private FileStream Open() =>
        new(FileName(0), FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 0);

    /// <summary>Appends one line, rotating first if it would take the file past the limit.</summary>
    private FileStream Append(FileStream stream, string line)
    {
        int length = Encoding.UTF8.GetMaxByteCount(line.Length) + 1;
        if (_buffer.Length < length)
        {
            _buffer = new byte[Math.Max(length, _buffer.Length * 2)];
        }

        int count = Encoding.UTF8.GetBytes(line, _buffer);
        _buffer[count++] = (byte)'\n';
        if (stream.Length > 0 && stream.Length + count > _fileBytes)
        {
            stream.Dispose();
            Rotate();
            stream = Open();
        }

        stream.Write(_buffer, 0, count);
        return stream;
    }

    /// <summary>
    /// Renames each exact <c>&lt;source&gt;.n.jsonl</c> one up, the live file last, but only
    /// up to the first free number: exactly <c>&lt;source&gt;.{files-1}.jsonl</c> is deleted,
    /// and only when every number below it is taken. A rotation that fails partway leaves a
    /// free number behind, so trying again on the next line deletes nothing more. The
    /// writer carries on appending to the live file meanwhile.
    /// </summary>
    private void Rotate()
    {
        try
        {
            int top = 1;
            while (top < _files - 1 && File.Exists(FileName(top)))
            {
                top++;
            }

            if (top == _files - 1)
            {
                File.Delete(FileName(top));
            }

            for (int n = top - 1; n >= 0; n--)
            {
                File.Move(FileName(n), FileName(n + 1));
            }
        }
        catch (Exception e) when (IsDiskFailure(e))
        {
            // Keep appending to the live file.
        }
    }

    private string FileName(int n) =>
        Path.Combine(_directory, n == 0 ? _source + ".jsonl" : string.Create(CultureInfo.InvariantCulture, $"{_source}.{n}.jsonl"));

    private string DroppedLine(long count)
    {
        using var output = new MemoryStream();
        using (var json = new Utf8JsonWriter(output))
        {
            json.WriteStartObject();
            json.WriteString("t", _time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            json.WriteString("l", "WARN");
            json.WriteString("c", "Bullseye.Diagnostics");
            json.WriteString("m", string.Create(CultureInfo.InvariantCulture, $"Dropped {count} log lines"));
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }
}
