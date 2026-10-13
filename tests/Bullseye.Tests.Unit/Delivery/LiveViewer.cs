using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>One message a viewer received.</summary>
internal sealed record ReceivedMessage(bool IsText, byte[] Payload)
{
    public string Text => Encoding.UTF8.GetString(Payload);
}

/// <summary>
/// A real WebSocket connection over a TCP connection on the loopback interface: the server end,
/// which a live session is given, and the client end, which stands for the browser. The client
/// reads from the moment <see cref="StartReading"/> is called and keeps every message, then
/// answers the server's close.
/// </summary>
internal sealed class LiveViewer : IAsyncDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly TcpClient _serverConnection;
    private readonly TcpClient _clientConnection;
    private readonly Lock _gate = new();
    private readonly List<ReceivedMessage> _messages = [];
    private readonly List<(int Count, TaskCompletionSource Reached)> _waiting = [];
    private readonly TaskCompletionSource<WebSocketCloseStatus?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _reading;

    private LiveViewer(TcpClient serverConnection, TcpClient clientConnection)
    {
        _serverConnection = serverConnection;
        _clientConnection = clientConnection;
        Server = WebSocket.CreateFromStream(serverConnection.GetStream(), new WebSocketCreationOptions { IsServer = true });
        Client = WebSocket.CreateFromStream(clientConnection.GetStream(), new WebSocketCreationOptions { IsServer = false });
    }

    public WebSocket Server { get; }

    public WebSocket Client { get; }

    public IReadOnlyList<ReceivedMessage> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages];
            }
        }
    }

    /// <summary>The binary messages behind the init segment: the fragments.</summary>
    public IReadOnlyList<ReceivedMessage> Fragments => [.. Messages.Where(message => !message.IsText).Skip(1)];

    /// <param name="reading">Whether the viewer reads from the start; otherwise from <see cref="StartReading"/> on.</param>
    /// <param name="bufferBytes">
    /// The size of the connection's buffers at both ends, for a test of a viewer that does not
    /// read: the smaller they are, the fewer bytes it takes until a send has to wait.
    /// </param>
    public static async Task<LiveViewer> ConnectAsync(bool reading = true, int? bufferBytes = null)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        if (bufferBytes is { } size)
        {
            // An accepted connection takes its buffers from the listener, and the window a
            // connection offers is settled when it is made.
            listener.Server.SendBufferSize = size;
            listener.Server.ReceiveBufferSize = size;
        }

        listener.Start();
        var client = new TcpClient { NoDelay = true };
        if (bufferBytes is { } clientSize)
        {
            client.ReceiveBufferSize = clientSize;
            client.SendBufferSize = clientSize;
        }

        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        TcpClient server = await listener.AcceptTcpClientAsync();

        // As Kestrel sets it: a fragment is not held back for the acknowledgement of the one before.
        server.NoDelay = true;
        var viewer = new LiveViewer(server, client);
        if (reading)
        {
            viewer.StartReading();
        }

        return viewer;
    }

    public void StartReading() => _reading ??= Task.Run(ReadAsync);

    /// <summary>Waits until the viewer holds this many messages.</summary>
    public Task UntilAsync(int count)
    {
        lock (_gate)
        {
            if (_messages.Count >= count)
            {
                return Task.CompletedTask;
            }

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Add((count, reached));
            return reached.Task.WaitAsync(Patience);
        }
    }

    /// <summary>The status the server closed with, once it has; null when the connection broke instead.</summary>
    public Task<WebSocketCloseStatus?> ClosedAsync() => _closed.Task.WaitAsync(Patience);

    /// <summary>Everything binary the viewer received, as a browser's source buffer would be given it: one file.</summary>
    public byte[] File() => [.. Messages.Where(message => !message.IsText).SelectMany(message => message.Payload)];

    public FragmentScan Scan()
    {
        using var file = new MemoryStream(File());
        return FragmentReader.Read(file);
    }

    public ValueTask DisposeAsync()
    {
        Server.Dispose();
        Client.Dispose();
        _serverConnection.Dispose();
        _clientConnection.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ReadAsync()
    {
        byte[] buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        try
        {
            while (true)
            {
                ValueWebSocketReceiveResult received = await Client.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    // The status first: a client that answers a close then waits a second for
                    // the server to drop the connection, which is the test's to do, not the session's.
                    _closed.TrySetResult(Client.CloseStatus);
                    await Client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    return;
                }

                message.Write(buffer, 0, received.Count);
                if (received.EndOfMessage)
                {
                    Add(new ReceivedMessage(received.MessageType == WebSocketMessageType.Text, message.ToArray()));
                    message.SetLength(0);
                }
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            _closed.TrySetResult(null);
        }
    }

    private void Add(ReceivedMessage message)
    {
        lock (_gate)
        {
            _messages.Add(message);
            foreach ((int count, TaskCompletionSource reached) in _waiting)
            {
                if (_messages.Count >= count)
                {
                    reached.TrySetResult();
                }
            }
        }
    }
}
