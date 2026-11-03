using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading.Channels;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Host.Talk;

/// <summary>
/// A maker's HTTP audio API as the way to a camera's speaker (Phase 1e, talk; D16): one POST to the talk profile's address whose body is
/// the voice, sent as it is spoken, until the talk is over. The body is raw G.711 under a declared length (<see cref="DeclaredLength"/>)
/// that is never reached, never chunked: a Dahua plays the body byte for byte, so a chunk's size line and line ends would reach the
/// speaker as loud clicks fifty times a second and bury a speaking voice. The talk ends by closing the connection short of the length. The login is HTTP digest only, never basic, and is .NET's own
/// (<see cref="SocketsHttpHandler.Credentials"/>). The body is asked for with <c>Expect: 100-continue</c>, so the camera's challenge comes
/// before any of the voice is sent; a camera that does not wait loses the few frames of the first, refused, try. Nothing logged here holds
/// the address or the login; the camera's answer is never read past its status.
/// </summary>
public sealed class HttpTalkSender : IBackchannelSender
{
    /// <summary>
    /// How many frames may wait for the camera's connection; a send beyond them waits, so a slow camera backs up into the talk socket's
    /// queue (which drops the oldest) and never grows memory here. Nothing is dropped here, so the speech held while the post opened
    /// goes out whole.
    /// </summary>
    public const int QueuedFrames = 8;

    /// <summary>
    /// The body's declared length, as these APIs are driven (Axis documents the same figure): about twenty minutes of G.711, far past the
    /// minute a camera allows one talk.
    /// </summary>
    public const long DeclaredLength = 9_999_999;

    private readonly HttpClient _http;
    private readonly FrameContent _body;
    private readonly Task<HttpResponseMessage> _posting;
    private readonly CancellationTokenSource _stop;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string _camera;
    private int _disposed;

    private HttpTalkSender(HttpClient http, FrameContent body, Task<HttpResponseMessage> posting, CancellationTokenSource stop, TimeProvider time, ILogger logger, string camera)
    {
        _http = http;
        _body = body;
        _posting = posting;
        _stop = stop;
        _time = time;
        _logger = logger;
        _camera = camera;
    }

    /// <summary>How long opening may take, and how long the camera has to answer once the body is over.</summary>
    public static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The handler a post goes through: no proxy, no redirect, the login as digest only for the camera's own address, and, when
    /// <paramref name="mayConnectTo"/> is given, only to addresses it allows (judged at every connect, as a stream's are).
    /// </summary>
    public static SocketsHttpHandler Handler(CoreTalk talk, Func<IPAddress, bool>? mayConnectTo)
    {
        ArgumentNullException.ThrowIfNull(talk);
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            PreAuthenticate = false,
            ConnectTimeout = AnswerTimeout,
            Expect100ContinueTimeout = TimeSpan.FromSeconds(1),
        };
        if (talk.UserName is { } user)
        {
            handler.Credentials = new CredentialCache { { new Uri(talk.Address.GetLeftPart(UriPartial.Authority)), "Digest", new NetworkCredential(user, talk.Password ?? string.Empty) } };
        }

        if (mayConnectTo is not null)
        {
            handler.ConnectCallback = async (context, cancellation) =>
            {
                string host = context.DnsEndPoint.Host.Trim('[', ']');
                IPAddress[] resolved = IPAddress.TryParse(host, out IPAddress? literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellation).ConfigureAwait(false);
                IPAddress[] allowed = [.. resolved.Where(mayConnectTo)];
                if (allowed.Length == 0)
                {
                    throw new HttpRequestException("The camera's address is not on a local network, so no connection was made.");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellation).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
        }

        return handler;
    }

    /// <summary>
    /// Starts the post and waits until the camera takes its body (it signed the login, and asked for the voice), within
    /// <see cref="AnswerTimeout"/>.
    /// </summary>
    /// <exception cref="IOException">The camera refused the post, or did not answer in time; nothing stays open.</exception>
    public static async Task<HttpTalkSender> OpenAsync(CoreTalk talk, HttpMessageHandler handler, TimeProvider time, ILogger logger, string camera, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(talk);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(camera);
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var body = new FrameContent();
        if (talk.ContentType is { } type && MediaTypeHeaderValue.TryParse(type, out MediaTypeHeaderValue? parsed))
        {
            body.Headers.ContentType = parsed;
        }

        var request = new HttpRequestMessage(HttpMethod.Post, talk.Address) { Content = body, Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        request.Headers.ExpectContinue = true;
        var stop = new CancellationTokenSource();
        Task<HttpResponseMessage> posting = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        using var limit = new CancellationTokenSource(AnswerTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
        string? refusal = null;
        try
        {
            Task first = await Task.WhenAny(body.Started, posting).WaitAsync(linked.Token).ConfigureAwait(false);
            if (first == posting)
            {
                // The camera answered before it took any of the voice: a refusal (a wrong login, a path it does not have).
                using HttpResponseMessage answer = await posting.ConfigureAwait(false);
                refusal = ((int)answer.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            await AbandonAsync(http, body, posting, stop).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            refusal = "no answer in time";
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            refusal = error.GetType().Name;
        }

        if (refusal is not null)
        {
            HostLog.TalkPostRefused(logger, camera, refusal);
            await AbandonAsync(http, body, posting, stop).ConfigureAwait(false);
            throw new IOException("The camera's audio API did not take the voice.");
        }

        return new HttpTalkSender(http, body, posting, stop, time, logger, camera);
    }

    /// <summary>Queues <paramref name="encoded"/> for the body; when <see cref="QueuedFrames"/> wait already, it waits for room.</summary>
    /// <exception cref="IOException">The post is over: the camera ended it, or the connection broke.</exception>
    public async ValueTask SendAsync(ReadOnlyMemory<byte> encoded, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) == 0 && !_posting.IsCompleted)
        {
            Task writing = _body.WriteAsync(encoded.ToArray(), cancellationToken).AsTask();
            if (await Task.WhenAny(writing, _posting).ConfigureAwait(false) != writing)
            {
                // The post ended while the frame waited for room: nothing reads the body any more, so the wait is ended with it.
                _body.Complete();
            }

            try
            {
                await writing.ConfigureAwait(false);
                return;
            }
            catch (System.Threading.Channels.ChannelClosedException)
            {
                // Fall through: the post is over.
            }
        }

        throw new IOException("The camera's audio API no longer takes the voice.");
    }

    /// <summary>Ends the body, waits for the camera's answer within <see cref="AnswerTimeout"/>, and closes the connection.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _body.Complete();
        string ended;
        try
        {
            using HttpResponseMessage answer = await _posting.WaitAsync(AnswerTimeout, _time).ConfigureAwait(false);
            ended = ((int)answer.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (HttpRequestException)
        {
            // The body stops short of its declared length, which is how a talk ends: .NET says so, and the connection is closed. A
            // connection that broke during the talk ends the same way and is logged the same.
            ended = "closed";
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or TimeoutException)
        {
            ended = error.GetType().Name;
        }

        HostLog.TalkPostEnded(_logger, _camera, ended);
        await AbandonAsync(_http, _body, _posting, _stop).ConfigureAwait(false);
    }

    private static async Task AbandonAsync(HttpClient http, FrameContent body, Task<HttpResponseMessage> posting, CancellationTokenSource stop)
    {
        body.Complete();
        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            (await posting.ConfigureAwait(false)).Dispose();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            // Stopping is how it ends.
        }

        http.Dispose();
        stop.Dispose();
    }

    /// <summary>
    /// The body: the frames as they come, each written and flushed at once. It may be sent more than once (the try the camera answered
    /// with its challenge, then the signed one); each send takes the frames from where the last left off.
    /// </summary>
    private sealed class FrameContent : HttpContent
    {
        private readonly Channel<byte[]> _frames;
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public FrameContent()
        {
            _frames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(QueuedFrames) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
        }

        public Task Started => _started.Task;

        public ValueTask WriteAsync(byte[] frame, CancellationToken cancellation) => _frames.Writer.WriteAsync(frame, cancellation);

        public void Complete() => _frames.Writer.TryComplete();

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            await SerializeToStreamAsync(stream, context, CancellationToken.None).ConfigureAwait(false);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            await foreach (byte[] frame in _frames.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = DeclaredLength;
            return true;
        }
    }
}
