using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Diagnostics;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>A stall the recorder marked as a gap: when it began and how long it lasted.</summary>
public sealed record StreamStallModel(DateTimeOffset Start, long DurationMs);

/// <summary>
/// What the box receives of one stream from its camera. A figure that is not known yet is null. The rates are over the last
/// 10 s of the stream; <paramref name="LastFrameAgeMs"/> is the box's clock now minus the newest frame's time, so a stream that went quiet shows an age that grows.
/// </summary>
public sealed record StreamIngestModel(
    string? Codec,
    int? Width,
    int? Height,
    double? FramesPerSecond,
    double? BitrateKbps,
    double? GopSeconds,
    long FramesReceived,
    long FramesWritten,
    long FramesDropped,
    long? LastFrameAgeMs,
    double? ClockDriftMs,
    long Reconnects,
    StreamStallModel? LastStall);

/// <summary>
/// One live socket to a browser. <paramref name="SendingForMs"/> is how long the send in progress has lasted (0 while idle), and
/// <paramref name="SlowSends"/> how many sends took a quarter of a second or more.
/// </summary>
public sealed record StreamSocketModel(long BytesSent, long SendingForMs, long SlowSends, long LongestSendMs, long OpenMs);

/// <summary>
/// The live viewers of this stream, this box to browsers. <paramref name="WaitingBytes"/> is the send queue of the slowest viewer in the media core,
/// <paramref name="ViewersTooSlow"/> how many viewers were cut off for not taking their frames since the stream started.
/// </summary>
public sealed record StreamRelayModel(int Viewers, long WaitingBytes, long ViewersTooSlow, int Sockets, IReadOnlyList<StreamSocketModel> Items);

/// <summary>The box: CPU as a share of the whole machine (0 to 100) for the media core, the control host and the whole machine; working sets in bytes.</summary>
public sealed record StreamBoxModel(double? MediaCpuPercent, double? ControlCpuPercent, double? SystemCpuPercent, long MediaWorkingSetBytes, long ControlWorkingSetBytes);

/// <summary>
/// One live audio transcode of the stream. <paramref name="Target"/> is the MSE codec string it makes (<c>opus</c>);
/// <paramref name="BitrateKbps"/> is measured on what it made since it started; <paramref name="CpuSecondsPerSecond"/> is the
/// time its encoder took per second it has run, since it started.
/// </summary>
public sealed record StreamAudioTranscodeStatsModel(string Target, int SampleRate, int Channels, double? BitrateKbps, int Listeners, double? CpuSecondsPerSecond);

/// <summary>
/// The audio of the stream: what the box receives of it, whether it is recorded, and who is given it live.
/// <paramref name="Codec"/> is the stream's (<c>PCMA</c>, <c>AAC</c>…, or <c>unsupported:</c> and the encoding for a track the
/// box cannot read, which is not received); <paramref name="FramesFilled"/> are the silent frames written into recordings
/// where the camera sent none; <paramref name="Listeners"/> are the live listeners given the audio as it came.
/// </summary>
public sealed record StreamAudioStatsModel(
    string Codec,
    int? SampleRate,
    int? Channels,
    double? BitrateKbps,
    long FramesReceived,
    long FramesFilled,
    long FramesDropped,
    bool Recorded,
    int Listeners,
    IReadOnlyList<StreamAudioTranscodeStatsModel> Transcodes);

/// <summary>A snapshot of one stream for the stats overlay. <paramref name="Audio"/> is null for a stream without audio.</summary>
public sealed record StreamStatsModel(string Role, string State, DateTimeOffset At, StreamIngestModel Ingest, StreamRelayModel Relay, StreamBoxModel Box, StreamAudioStatsModel? Audio);

/// <summary>
/// <c>GET devices/{id}/streams/{role}/stats</c>: per-stream measurements for the "stats for nerds" overlay (a project decision:
/// measure, do not alter). The numbers are counters the media core and the relay already keep; the answer holds no camera address,
/// no login and nothing the camera said.
/// </summary>
public static class StreamStatsApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("devices/{id}/streams/{role}/stats", StatsAsync)
            .WithName("GetStreamStats").WithTags("Video")
            .RequireAccess(AccessAction.ViewLive)
            .Produces<StreamStatsModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> StatsAsync(string id, string role, CameraStore cameras, IMediaCore media, RelayRegistry relay, CpuMeter cpu, TimeProvider time, CancellationToken cancellation)
    {
        if (!CameraIds.IsCanonical(id) || cameras.Find(id) is null || role is not ("main" or "sub"))
        {
            return Problems.Missing("The stream");
        }

        Wire.StatusReply status;
        try
        {
            status = await media.GetStatusAsync(cancellation).ConfigureAwait(false);
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }

        Wire.StreamRole wireRole = role == "sub" ? Wire.StreamRole.Sub : Wire.StreamRole.Main;
        Wire.StreamStatus? stream = status.Streams.FirstOrDefault(each => each.CameraId == id && each.Role == wireRole);
        if (stream is null)
        {
            return Problems.Missing("The stream");
        }

        return Results.Ok(Build(role, stream, status, relay.Sockets(id, role), cpu.Read().Process, time.GetUtcNow()));
    }

    /// <summary>The answer from what the media core said and what the relay counted; <paramref name="now"/> is the box's clock.</summary>
    public static StreamStatsModel Build(string role, Wire.StreamStatus stream, Wire.StatusReply status, IReadOnlyList<RelaySocketStats> sockets, double? controlCpu, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(sockets);
        long? age = stream.HasLastFrameUnixMs ? Math.Max(0, now.ToUnixTimeMilliseconds() - stream.LastFrameUnixMs) : null;
        var ingest = new StreamIngestModel(
            stream.Codec.Length == 0 ? null : stream.Codec,
            stream.Width > 0 ? stream.Width : null,
            stream.Height > 0 ? stream.Height : null,
            stream.HasFramesPerSecond ? Math.Round(stream.FramesPerSecond, 2) : null,
            stream.HasBitsPerSecond ? Math.Round(stream.BitsPerSecond / 1000, 0) : null,
            stream.HasGopSeconds ? Math.Round(stream.GopSeconds, 2) : null,
            stream.FramesReceived,
            stream.FramesWritten,
            stream.FramesDropped,
            age,
            stream.HasClockDriftMs ? Math.Round(stream.ClockDriftMs, 1) : null,
            stream.Reconnects,
            stream.HasLastStallUnixMs ? new StreamStallModel(DateTimeOffset.FromUnixTimeMilliseconds(stream.LastStallUnixMs), stream.HasLastStallMs ? stream.LastStallMs : 0) : null);

        List<StreamSocketModel> items =
        [
            .. sockets.Select(each => new StreamSocketModel(
                each.BytesSent,
                each.SendingSinceMs == 0 ? 0 : Math.Max(0, now.ToUnixTimeMilliseconds() - each.SendingSinceMs),
                each.SlowSends,
                (long)each.LongestSend.TotalMilliseconds,
                (long)Math.Max(0, (now - each.OpenedAt).TotalMilliseconds))),
        ];

        var box = new StreamBoxModel(
            status.HasProcessCpuPercent ? Math.Round(status.ProcessCpuPercent, 1) : null,
            controlCpu is { } own ? Math.Round(own, 1) : null,
            status.HasSystemCpuPercent ? Math.Round(status.SystemCpuPercent, 1) : null,
            status.WorkingSetBytes,
            Environment.WorkingSet);

        string state = stream.State switch
        {
            Wire.StreamStatusState.Receiving => "receiving",
            Wire.StreamStatusState.Reconnecting => "reconnecting",
            Wire.StreamStatusState.Stopped => "stopped",
            _ => "connecting",
        };
        return new StreamStatsModel(role, state, now, ingest, new StreamRelayModel(stream.LiveViewers, stream.LiveWaitingBytes, stream.LiveViewersTooSlow, items.Count, items), box, Audio(stream));
    }

    /// <summary>The stream's audio, or null when it has none.</summary>
    private static StreamAudioStatsModel? Audio(Wire.StreamStatus stream)
    {
        if (stream.AudioCodec.Length == 0)
        {
            return null;
        }

        return new StreamAudioStatsModel(
            stream.AudioCodec,
            stream.AudioSampleRate > 0 ? stream.AudioSampleRate : null,
            stream.AudioChannels > 0 ? stream.AudioChannels : null,
            stream.HasAudioBitsPerSecond ? Math.Round(stream.AudioBitsPerSecond / 1000, 1) : null,
            stream.AudioFramesReceived,
            stream.AudioFramesFilled,
            stream.AudioFramesDropped,
            stream.AudioRecorded,
            stream.AudioListeners,
            [
                .. stream.AudioTranscodes.Select(each => new StreamAudioTranscodeStatsModel(
                    each.Target,
                    each.AudioSampleRate,
                    each.AudioChannels,
                    each.HasBitsPerSecond ? Math.Round(each.BitsPerSecond / 1000, 1) : null,
                    each.Listeners,
                    each.RunningMs > 0 ? Math.Round(each.CpuSeconds * 1000 / each.RunningMs, 4) : null)),
            ]);
    }
}
