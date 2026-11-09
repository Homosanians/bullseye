using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// The AI host's <c>RunReplay</c>: one analysis replay at a time on the box, a second one answered <c>busy</c>. It checks the
/// request, parses its camera as live parses a camera (<see cref="AnalysisRuntime.Parse"/>), picks the recorded stream and the
/// width the request names, and runs a <see cref="ReplayJob"/> on the model live analysis has in force, which its first batch
/// names. It never loads, switches or names a model itself: the model is the runtime's, set only by configuration pushes, so a
/// box with no model in force yet (no configuration applied) answers <c>unavailable</c>.
/// </summary>
public sealed class ReplayService
{
    private readonly InferenceWorker _worker;
    private readonly IRecordedReader? _reader;
    private readonly Func<string, IDecoder>? _decoders;
    private readonly Func<int> _analysisWidth;
    private readonly Func<string, StreamFormat?> _liveFormat;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private int _running;

    /// <param name="reader">The recorded reads; null when the feed is off (every replay ends <c>unavailable</c>).</param>
    /// <param name="decoders">Makes a decoder for an <c>analysis.hw_decode</c> value; null without FFmpeg (every replay ends <c>unavailable</c>).</param>
    /// <param name="analysisWidth">The width live analysis decodes at now.</param>
    /// <param name="liveFormat">The format a camera's live sub stream runs at, null when it is not running: its width is the one live decoded at.</param>
    public ReplayService(
        InferenceWorker worker, IRecordedReader? reader, Func<string, IDecoder>? decoders, Func<int> analysisWidth, Func<string, StreamFormat?> liveFormat,
        TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(analysisWidth);
        ArgumentNullException.ThrowIfNull(liveFormat);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _worker = worker;
        _reader = reader;
        _decoders = decoders;
        _analysisWidth = analysisWidth;
        _liveFormat = liveFormat;
        _time = time;
        _logger = logger;
    }

    /// <summary>Tests only: sees what each replay's pipeline hands its sink.</summary>
    internal IPipelineSink? Watch { get; set; }

    /// <summary>Whether a replay runs now.</summary>
    public bool Running => Volatile.Read(ref _running) != 0;

    public Task RunAsync(ReplayRequest request, IServerStreamWriter<ReplayBatch> writer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return RunAsync(request, writer.WriteAsync, cancellation);
    }

    /// <exception cref="RpcException">The request is not one a replay can run (<see cref="StatusCode.InvalidArgument"/>).</exception>
    public async Task RunAsync(ReplayRequest request, Func<ReplayBatch, Task> write, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(write);
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            await write(Ended(ReplayReasons.Busy)).ConfigureAwait(false);
            return;
        }

        try
        {
            (CameraSettings settings, RecordedRole role, int width) = Check(request);
            if (_reader is null || _decoders is null)
            {
                await write(Ended(ReplayReasons.Unavailable)).ConfigureAwait(false);
                return;
            }

            // No model in force: loading one here would change live's model behind the runtime's back. A box with detection off on
            // every camera still has one named by its configuration push (the runtime applies the model whatever the cameras).
            if (_worker.Status.Model.Length == 0)
            {
                AiLog.ReplayFailed(_logger, request.ReplayId, "model", "no model is in force on this box");
                await write(Ended(ReplayReasons.Unavailable)).ConfigureAwait(false);
                return;
            }

            using var job = new ReplayJob(request, settings, _reader, _decoders(request.HwDecode), _worker, width, role, _time, _logger, Watch);
            await job.RunAsync(write, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The caller went away before the replay began.
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private (CameraSettings Settings, RecordedRole Role, int Width) Check(ReplayRequest request)
    {
        if (request.Camera is not { CameraId.Length: > 0 } wire)
        {
            throw Invalid("The replay names no camera.");
        }

        if (request.Grant.Length == 0)
        {
            // The AI host never reads without the control host's grant, nor makes one.
            throw Invalid("The replay carries no read grant.");
        }

        if (request.PrerollFromUnixMs > request.FromUnixMs || request.FromUnixMs >= request.ToUnixMs)
        {
            throw Invalid("The replay's span must run forward, its pre-roll before it.");
        }

        // The settings live gets, with the detector on: a camera whose detection is off is replayed as if it were on.
        CameraAnalysis camera = wire.Clone();
        camera.Detector = true;
        CameraSettings settings = AnalysisRuntime.Parse(camera, out string? problem) ?? throw Invalid("The replay's camera settings do not parse: " + problem);
        int live = _analysisWidth();
        return request.Stream switch
        {
            ReplayJob.Sub => (settings, RecordedRole.Sub, live),
            ReplayJob.MainScaled => (settings, RecordedRole.Main, _liveFormat(camera.CameraId) is { Width: > 0 } format ? Math.Min(live, format.Width) : live),
            ReplayJob.MainFull => (settings, RecordedRole.Main, int.MaxValue),
            _ => throw Invalid($"The replay's stream {request.Stream} is not sub, main_scaled or main_full."),
        };
    }

    private static RpcException Invalid(string message) => new(new Status(StatusCode.InvalidArgument, message));

    private static ReplayBatch Ended(string reason) => new() { End = new ReplayEnd { State = ReplayStates.Failed, Reason = reason } };
}
