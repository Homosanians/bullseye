using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>A socket whose other side takes as many messages as the test allows, and says when one waits.</summary>
internal sealed class BlockingSocket(int sends = int.MaxValue) : WebSocket
{
    private readonly SemaphoreSlim _allowed = new(sends);
    private readonly Channel<JsonElement> _sent = Channel.CreateUnbounded<JsonElement>();
    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<(int, string?)> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebSocketState _state = WebSocketState.Open;

    public int? CloseCode => _closed.Task.IsCompletedSuccessfully ? _closed.Task.Result.Item1 : null;

    /// <summary>Whether the line is found dead just as the server closes.</summary>
    public bool DiesInClose { get; init; }

    /// <summary>Whether the close finds no room on the way, and waits until the line is given up.</summary>
    public bool HoldsTheClose { get; init; }

    public override WebSocketCloseStatus? CloseStatus => null;

    public override string? CloseStatusDescription => null;

    public override WebSocketState State => _state;

    public override string? SubProtocol => null;

    public void Allow(int more) => _allowed.Release(more);

    /// <summary>The close that <see cref="HoldsTheClose"/> goes out after all. It is not answered.</summary>
    public void TakeTheClose()
    {
        _state = WebSocketState.CloseSent;
        _held.TrySetResult();
    }

    /// <summary>The line is dead and the server's own socket found out: it is aborted, and the read under way ends as cancelled.</summary>
    public void Die()
    {
        _state = WebSocketState.Aborted;
        _closed.TrySetCanceled();
        _held.TrySetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));
    }

    /// <summary>How many messages were taken that the test has not asked for yet.</summary>
    public int Unread => _sent.Reader.Count;

    /// <summary>The next message that was taken.</summary>
    public Task<JsonElement> SentAsync() => _sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>Completes once a message waits to be taken.</summary>
    public Task WaitingAsync() => _waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));

    /// <summary>Completes once the server began to close.</summary>
    public Task ClosingAsync() => _closing.Task.WaitAsync(TimeSpan.FromSeconds(30));

    public Task<(int Code, string? Reason)> ClosedAsync() => _closed.Task.WaitAsync(TimeSpan.FromSeconds(30));

    public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        if (!_allowed.Wait(0, CancellationToken.None))
        {
            _waiting.TrySetResult();
            await _allowed.WaitAsync(cancellationToken);
        }

        _sent.Writer.TryWrite(JsonDocument.Parse(Encoding.UTF8.GetString(buffer)).RootElement);
    }

    /// <summary>The other side says nothing, and answers a close with its own.</summary>
    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        await _closed.Task.WaitAsync(cancellationToken);
        return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
    }

    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        if (DiesInClose)
        {
            Die();
            throw new OperationCanceledException();
        }

        _closing.TrySetResult();
        if (HoldsTheClose)
        {
            return _held.Task;
        }

        _state = WebSocketState.CloseSent;
        _closed.TrySetResult(((int)closeStatus, statusDescription));
        return Task.CompletedTask;
    }

    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
        CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

    /// <summary>Ends the read under way as well, as the framework's own does.</summary>
    public override void Abort() => Die();

    public override void Dispose() => _allowed.Dispose();
}
