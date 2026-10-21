using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// One clip variant of a switched stream: the same pictures as every other variant of the
/// stream, encoded with its keyframe at another frame. Its first frame, a keyframe, is the
/// clip's frame <see cref="Offset"/>.
/// </summary>
public sealed record ClipVariant(int Offset, IReadOnlyList<byte[]> Frames, IReadOnlyList<bool> Keyframes);

/// <summary>
/// An H.264 stream with a long group of pictures that can send a keyframe when asked, the way a
/// camera honours ONVIF SetSynchronizationPoint. Live encoding cannot be told to, so the stream is
/// cut from clips encoded beforehand (see encode.sh): variants of one looping clip with the same
/// pictures and their keyframes at different frames. The stream plays one variant; asked for a
/// keyframe (<see cref="RequestKeyframe"/>), it changes to the variant whose keyframe comes first
/// and changes at that keyframe, which is a clean start for a decoder. A stream that is never
/// asked is a plain loop of one variant, one keyframe per loop.
/// <para>
/// The stream is Annex-B with access unit delimiters, one frame every 40 ms, written to every
/// TCP client of <see cref="ServeAsync"/>: in the simulator the camera container's ffmpeg reads
/// it and publishes it on the RTSP server. A client that connects starts at the next keyframe
/// of any variant, as a camera's stream starts at a keyframe.
/// </para>
/// </summary>
public sealed class SwitchedFeed
{
    /// <summary>Frames a second.</summary>
    public const int FrameRate = 25;

    private static readonly TimeSpan FrameTime = TimeSpan.FromSeconds(1.0 / FrameRate);

    private readonly IReadOnlyList<ClipVariant> _variants;
    private readonly int _length;
    private readonly Lock _gate = new();
    private readonly List<Client> _clients = [];
    private int _variant;
    private bool _asked;
    private long _position;

    /// <param name="variants">At least one; all of the same length, in frames.</param>
    public SwitchedFeed(string name, IReadOnlyList<ClipVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0 || variants.Any(variant => variant.Frames.Count != variants[0].Frames.Count || !variant.Keyframes[0]))
        {
            throw new ArgumentException("Variants of one length, each starting with a keyframe, are needed.", nameof(variants));
        }

        Name = name;
        _variants = variants;
        _length = variants[0].Frames.Count;
    }

    /// <summary>The stream's path on the RTSP server, such as gop15/main.</summary>
    public string Name { get; }

    /// <summary>How many keyframe requests were honoured so far.</summary>
    public int Honoured { get; private set; }

    /// <summary>The camera was asked for a keyframe: it comes at the soonest keyframe of any variant.</summary>
    public void RequestKeyframe()
    {
        lock (_gate)
        {
            _asked = true;
        }
    }

    /// <summary>The next frame of the stream, and whether it is a keyframe. Advances by one frame.</summary>
    public (byte[] Frame, bool Keyframe) Next()
    {
        lock (_gate)
        {
            int at = (int)(_position % _length);
            if (_asked)
            {
                for (int v = 0; v < _variants.Count; v++)
                {
                    int local = Local(_variants[v], at);
                    if (_variants[v].Keyframes[local])
                    {
                        _variant = v;
                        break;
                    }
                }
            }

            ClipVariant current = _variants[_variant];
            int index = Local(current, at);
            bool keyframe = current.Keyframes[index];
            if (keyframe && _asked)
            {
                _asked = false;
                Honoured++;
            }

            _position++;
            return (current.Frames[index], keyframe);
        }
    }

    private int Local(ClipVariant variant, int at) => ((at - variant.Offset) % _length + _length) % _length;

    /// <summary>
    /// Plays the stream in real time and writes it to every client that connects to
    /// <paramref name="endpoint"/>, until cancelled. A new client is sent nothing before a keyframe.
    /// </summary>
    public async Task ServeAsync(IPEndPoint endpoint, CancellationToken cancellation)
    {
        using var listener = new TcpListener(endpoint);
        listener.Start();
        Task accepting = AcceptAsync(listener, cancellation);
        var clock = Stopwatch.StartNew();
        try
        {
            for (long tick = 0; !cancellation.IsCancellationRequested; tick++)
            {
                TimeSpan wait = (FrameTime * tick) - clock.Elapsed;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, cancellation).ConfigureAwait(false);
                }

                (byte[] frame, bool keyframe) = Next();
                Client[] clients;
                lock (_gate)
                {
                    clients = [.. _clients];
                }

                foreach (Client client in clients)
                {
                    if (!client.Started && !keyframe)
                    {
                        continue;
                    }

                    client.Started = true;
                    if (!client.TryWrite(frame))
                    {
                        lock (_gate)
                        {
                            _clients.Remove(client);
                        }

                        client.Dispose();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            listener.Stop();
            await accepting.ConfigureAwait(false);
            lock (_gate)
            {
                foreach (Client client in _clients)
                {
                    client.Dispose();
                }

                _clients.Clear();
            }
        }
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                TcpClient tcp = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
                tcp.NoDelay = true;
                lock (_gate)
                {
                    _clients.Add(new Client(tcp));

                    // A client starts at a keyframe: the soonest one of any variant, as if asked.
                    _asked = true;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Reads the variants of one stream from <paramref name="directory"/>: files named
    /// <c>{prefix}-o{offset}.h264</c>, Annex-B with an access unit delimiter in front of every frame.
    /// </summary>
    public static IReadOnlyList<ClipVariant> Load(string directory, string prefix)
    {
        var variants = new List<ClipVariant>();
        foreach (string path in Directory.GetFiles(directory, prefix + "-o*.h264"))
        {
            string offset = Path.GetFileNameWithoutExtension(path)[(prefix.Length + 2)..];
            variants.Add(Split(int.Parse(offset, NumberStyles.None, CultureInfo.InvariantCulture), File.ReadAllBytes(path)));
        }

        return [.. variants.OrderBy(variant => variant.Offset)];
    }

    /// <summary>One variant's frames, cut at its access unit delimiters, each written with its delimiter in front.</summary>
    public static ClipVariant Split(int offset, byte[] annexB)
    {
        ArgumentNullException.ThrowIfNull(annexB);
        var starts = new List<int>();
        for (int i = 0; i + 4 < annexB.Length; i++)
        {
            // A delimiter: a start code and NAL type 9.
            if (annexB[i] == 0 && annexB[i + 1] == 0 && annexB[i + 2] == 1 && (annexB[i + 3] & 0x1F) == 9)
            {
                starts.Add(i > 0 && annexB[i - 1] == 0 ? i - 1 : i);
            }
        }

        var frames = new List<byte[]>();
        var keyframes = new List<bool>();
        for (int f = 0; f < starts.Count; f++)
        {
            int end = f + 1 < starts.Count ? starts[f + 1] : annexB.Length;
            byte[] frame = annexB[starts[f]..end];
            frames.Add(frame);
            keyframes.Add(HasIdr(frame));
        }

        return new ClipVariant(offset, frames, keyframes);
    }

    private static bool HasIdr(byte[] frame)
    {
        for (int i = 0; i + 3 < frame.Length; i++)
        {
            if (frame[i] == 0 && frame[i + 1] == 0 && frame[i + 2] == 1 && (frame[i + 3] & 0x1F) == 5)
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Client(TcpClient tcp) : IDisposable
    {
        private readonly NetworkStream _stream = tcp.GetStream();

        public bool Started { get; set; }

        /// <summary>False when the client is gone or does not keep up (a write that does not finish in a second).</summary>
        public bool TryWrite(byte[] frame)
        {
            try
            {
                _stream.WriteTimeout = 1000;
                _stream.Write(frame);
                return true;
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
            {
                return false;
            }
        }

        public void Dispose() => tcp.Dispose();
    }
}
