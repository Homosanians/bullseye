using System.Net.WebSockets;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// A live session on a socket that fails in ways no real one is known to: what the session's
/// last lines of defence do. One viewer's bug ends that viewer's session, in order, and nothing else.
/// </summary>
public class LiveSessionFaultTests
{
    private const int TestTimeout = 60_000;

    private static LiveHub Started()
    {
        var hub = new LiveHub(1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        hub.Publish(Delta(F));
        return hub;
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_failure_nobody_foresaw_closes_the_viewer_with_1011_and_does_not_leave_the_session()
    {
        LiveHub hub = Started();
        using var socket = new FaultySocket { SendFails = true };

        await LiveSession.RunAsync(socket, hub.Subscribe()!, CancellationToken.None).WaitAsync(LiveViewer.Patience);

        Assert.Equal(WebSocketCloseStatus.InternalServerError, socket.ClosedWith);
        Assert.Equal(0, hub.Viewers);

        // The stream and the next viewer know nothing of it.
        Assert.Equal(0, hub.Faults);
        using LiveSubscription next = hub.Subscribe()!;
        Assert.Equal(2, next.Backlog.Count);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_close_that_fails_in_a_way_nobody_foresaw_still_ends_the_session_in_order()
    {
        LiveHub hub = Started();
        using var socket = new FaultySocket { CloseFails = true };
        Task session = LiveSession.RunAsync(socket, hub.Subscribe()!, CancellationToken.None);
        await socket.Sent(3).WaitAsync(LiveViewer.Patience);

        hub.Close();
        await session.WaitAsync(LiveViewer.Patience);

        // The reader was stopped, not left behind on a socket nobody owns any more.
        Assert.True(socket.ReadWasCancelled);
        Assert.Equal(0, hub.Viewers);
    }

    /// <summary>A socket that is open, takes what it is sent, hears nothing from its viewer, and fails where it is told to.</summary>
    private sealed class FaultySocket : WebSocket
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly List<(int Count, TaskCompletionSource Reached)> _waiting = [];
        private WebSocketState _state = WebSocketState.Open;
        private int _sent;

        public bool SendFails { get; init; }

        public bool CloseFails { get; init; }

        public WebSocketCloseStatus? ClosedWith { get; private set; }

        public bool ReadWasCancelled { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => _state;

        public override string? SubProtocol => null;

        public Task Sent(int count)
        {
            lock (_gate)
            {
                if (_sent >= count)
                {
                    return Task.CompletedTask;
                }

                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiting.Add((count, reached));
                return reached.Task;
            }
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (SendFails)
            {
                throw new InvalidOperationException("A bug in the session or under it.");
            }

            lock (_gate)
            {
                _sent++;
                foreach ((int count, TaskCompletionSource reached) in _waiting)
                {
                    if (_sent >= count)
                    {
                        reached.TrySetResult();
                    }
                }
            }

            return Task.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            try
            {
                await _closed.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                ReadWasCancelled = true;
                throw;
            }

            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, null);
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            if (CloseFails)
            {
                throw new InvalidOperationException("A bug under the close.");
            }

            ClosedWith = closeStatus;
            _state = WebSocketState.Closed;
            _closed.TrySetResult();
            return Task.CompletedTask;
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

        public override void Abort() => _state = WebSocketState.Aborted;

        public override void Dispose()
        {
        }
    }
}
