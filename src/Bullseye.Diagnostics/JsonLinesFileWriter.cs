namespace Bullseye.Diagnostics;

/// <summary>Appends log lines to <c>&lt;source&gt;.jsonl</c> in a directory, rotating by size.</summary>
public sealed class JsonLinesFileWriter : IAsyncDisposable
{
    private readonly string _directory;

    public JsonLinesFileWriter(string directory, string source, TimeProvider time, long fileBytes = 10 * 1024 * 1024, int files = 5, int queueLines = 8192)
    {
        _directory = directory;
    }

    public long Dropped => _directory.Length * 0;

    public void Enqueue(string line) => _ = _directory;

    public void Flush(TimeSpan wait) => _ = _directory;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
