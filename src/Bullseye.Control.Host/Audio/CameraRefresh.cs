using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Bullseye.Control.Onvif;
using Bullseye.Security;

namespace Bullseye.Control.Host.Audio;

/// <summary>
/// Reads a camera's audio facts over ONVIF and keeps them (at adoption and at each refresh), and applies the wanted camera settings
///: each stream is set to the first codec of <c>camera.prefer.video_codecs</c> and <c>camera.prefer.audio_codecs</c> that it
/// offers, when it holds another. An empty list asks the camera nothing; audio is never turned on. Each change is audited, raises the
/// stream's restart counter and pushes the configuration, as a user's change does.
/// </summary>
public sealed class CameraRefresh(CameraStore cameras, SettingsStore settings, AudioFactsReader reader, StreamTuning tuning, MediaLink link, IAuditLog audit, ILoggerFactory loggers, TimeProvider time, TalkCheck? talk = null)
{
    /// <summary>The longest the read (and switch) after an adoption may take; it never fails the adoption.</summary>
    public static readonly TimeSpan AdoptionLimit = TimeSpan.FromSeconds(15);

    private readonly ILogger _log = loggers.CreateLogger(ControlLog.AdoptionCategory);

    /// <summary>
    /// The change the wanted audio codecs make to a stream: the first of <paramref name="wanted"/> it offers (its rates made whole against
    /// the options when written), or null when it leaves the stream alone: nothing wanted, audio not on, none offered, or held already.
    /// </summary>
    public static AudioEncoderSettings? PlanAudio(IReadOnlyList<string> wanted, StreamAudioFacts stream)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.State != AudioStates.On)
        {
            return null;
        }

        WantedCodec pick = WantedCodecs.Pick(wanted, stream.Options.Select(option => option.Encoding), stream.Current?.Encoding);
        return pick.Outcome == WantedCodecOutcome.Change ? new AudioEncoderSettings(pick.Codec, null, null) : null;
    }

    /// <summary>A codec in the words of an audit line: H.264, H.265, G.711, G.726, AAC.</summary>
    private static string Words(string codec) => codec switch
    {
        "H264" or "H265" => EncoderWords.Codec(codec),
        "G711" => "G.711",
        "G726" => "G.726",
        _ => codec,
    };

    /// <summary>
    /// Reads the camera's audio, switches to AAC where the setting asks, and keeps the facts. Null for a camera that has no ONVIF
    /// (added by its stream addresses): nothing is read.
    /// </summary>
    /// <exception cref="StreamTuneException">The camera's audio could not be read, or its login cannot be opened (<see cref="TuneFailure.LoginRefused"/>).</exception>
    public async Task<CameraAudioFacts?> RefreshAsync(string cameraId, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        if (cameras.Find(cameraId) is not { } camera || camera.DeviceService is not { } deviceService || string.IsNullOrEmpty(camera.MainProfile))
        {
            return null;
        }

        CameraSecret secret;
        try
        {
            secret = cameras.Secret(cameraId);
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            throw new StreamTuneException("The camera's login cannot be opened.", error) { Failure = TuneFailure.LoginRefused };
        }

        var roles = new AudioRoles(camera.MainProfile, camera.SubProfile);
        CameraAudioFacts facts = await reader.ReadCameraAsync(deviceService, secret.UserName, secret.Password, roles, cancellation).ConfigureAwait(false);
        string streams = string.Join(", ", facts.Streams.Select(stream => $"{stream.Role} {stream.State}{(stream.Current?.Encoding is { } encoding ? " " + encoding : string.Empty)}"));
        ControlLog.AudioRead(_log, cameraId, facts.HasInput, streams);

        // What the talk check found before stays until a check settles it again: one that could not be done is not "not supported".
        Talk.TalkFacts? talkBefore = cameras.AudioFacts(cameraId)?.Talk;
        facts = facts with { Talk = talkBefore };
        try
        {
            EffectiveSettings wanted = settings.Resolve(cameraId).Settings;
            foreach ((string role, string profile) in roles.Each())
            {
                var target = new TuneTarget(deviceService, secret.UserName, secret.Password, profile);
                if (wanted.PreferAudioCodecs.Count > 0 && facts.For(role) is { State: AudioStates.On } stream)
                {
                    if (PlanAudio(wanted.PreferAudioCodecs, stream) is { } change)
                    {
                        facts = facts.With(await SwitchAudioAsync(camera, target, stream, change, cancellation).ConfigureAwait(false));
                    }
                    else if (WantedCodecs.Pick(wanted.PreferAudioCodecs, stream.Options.Select(option => option.Encoding), stream.Current?.Encoding).Outcome == WantedCodecOutcome.NoneOffered)
                    {
                        ControlLog.WantedCodecNoneOffered(_log, camera.Id, role, "audio");
                    }
                }
            }

            // Talk: whether the camera can play the voice, and how. A read: the camera plays nothing.
            if (talk is not null)
            {
                Uri[] addresses = secret.SubAddress is { } sub ? [secret.MainAddress, sub] : [secret.MainAddress];
                var target = new TalkTarget(camera.Manufacturer, deviceService, secret.UserName, secret.Password, addresses);
                try
                {
                    // The check keeps to its own budget (TalkCheck.Budget); the read's limit cutting it short leaves talk as it was.
                    if (await talk.CheckAsync(cameraId, target, cancellation).ConfigureAwait(false) is { } found)
                    {
                        facts = facts with { Talk = found };
                    }
                }
                catch (OperationCanceledException)
                {
                    // The audio was read: it is kept below, and talk stays as it was (not checked) until the next refresh.
                    ControlLog.TalkCheckCut(_log, cameraId);
                }
            }

            // The video encoder last, after the audio and talk facts are in hand: its read and set are the slowest calls, so an
            // adoption's limit cuts them, not the facts. It is asked only when a video codec is wanted: an empty list costs the camera nothing.
            if (wanted.PreferVideoCodecs.Count > 0 && !cancellation.IsCancellationRequested)
            {
                foreach ((string role, string profile) in roles.Each())
                {
                    await SwitchVideoAsync(camera, role, new TuneTarget(deviceService, secret.UserName, secret.Password, profile), wanted.PreferVideoCodecs, cancellation).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // Kept even when a later switch is cancelled, so that one that went through is in the facts. A change of talk reaches the
            // media core as its talk target (the save moved the configuration version on).
            if (cameras.SaveAudioFacts(cameraId, facts) && !Equals(talkBefore, facts.Talk))
            {
                link.Changed();
            }
        }

        return facts;
    }

    /// <summary>
    /// Starts the read after a camera was adopted, in the background: the adoption's answer never waits for it, and its request's
    /// cancellation does not reach it. Bounded by <see cref="AdoptionLimit"/> and <paramref name="stopping"/> (the server stopping).
    /// </summary>
    public Task StartAdopted(string cameraId, CancellationToken stopping) =>
        Task.Run(() => AdoptedAsync(cameraId, stopping), CancellationToken.None);

    /// <summary>The read after a camera was adopted, bounded by <see cref="AdoptionLimit"/>. A camera that cannot be read is adopted all the same; the log says why. Never throws.</summary>
    public async Task AdoptedAsync(string cameraId, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using var limit = new CancellationTokenSource(AdoptionLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
        try
        {
            await RefreshAsync(cameraId, linked.Token).ConfigureAwait(false);
        }
        catch (StreamTuneException error)
        {
            ControlLog.AudioReadFailed(_log, cameraId, error.Failure);
        }
        catch (OperationCanceledException)
        {
            ControlLog.AudioReadFailed(_log, cameraId, TuneFailure.Unreachable);
        }
#pragma warning disable CA1031 // A background read after an adoption has no one to throw to; the log says it failed.
        catch (Exception)
#pragma warning restore CA1031
        {
            ControlLog.AudioReadFailed(_log, cameraId, TuneFailure.Unreadable);
        }
    }

    /// <summary>Keeps what a stream's audio encoder holds after a user set it, so the facts answer it without asking the camera again.</summary>
    public void Remember(string cameraId, StreamAudioFacts stream)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        if (cameras.AudioFacts(cameraId) is { } known && known.For(stream.Role) is not null)
        {
            cameras.SaveAudioFacts(cameraId, known.With(stream));
        }
    }

    /// <summary>Keeps what a stream's audio encoder holds after a user set it (the stream is on now).</summary>
    public void RememberSet(string cameraId, string role, AudioEncoderSettings current)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(current);
        if (cameras.AudioFacts(cameraId) is { } known && known.For(role) is { } stream)
        {
            cameras.SaveAudioFacts(cameraId, known.With(stream with { State = AudioStates.On, Current = current, CanTurnOn = true }));
        }
    }

    private async Task<StreamAudioFacts> SwitchAudioAsync(CameraRecord camera, TuneTarget target, StreamAudioFacts stream, AudioEncoderSettings wanted, CancellationToken cancellation)
    {
        string codec = wanted.Encoding!;
        try
        {
            // Never turns audio on. Once the set is sent, the read-back runs on its own bound (AudioConfig), and the audit, the restart
            // counter and the facts below take no cancellation: a change the camera took is always recorded.
            AudioApplied applied = await reader.ApplyAsync(target, wanted, cancellation, allowTurnOn: false).ConfigureAwait(false);
            ControlLog.WantedCodecSet(_log, camera.Id, stream.Role, "audio", codec, applied.Differences.Count, applied.RestartExpected);
            Changed(camera, stream.Role, "audio", codec, applied.RestartExpected);
            return stream with { Current = applied.ReadBack ?? applied.Asked };
        }
        catch (StreamTuneException error)
        {
            ControlLog.WantedCodecRefused(_log, camera.Id, stream.Role, "audio", codec, error.Failure);
            return stream;
        }
    }

    /// <summary>Reads the stream's video encoder and sets it to the first wanted codec it offers, when it holds another. A failure leaves the stream as it is.</summary>
    private async Task SwitchVideoAsync(CameraRecord camera, string role, TuneTarget target, IReadOnlyList<string> wanted, CancellationToken cancellation)
    {
        // A codec a user chose for this stream by hand wins: the encoder is not even read.
        if (cameras.VideoCodecByHand(camera.Id, role) is { } byHand)
        {
            ControlLog.WantedCodecKeptByHand(_log, camera.Id, role, byHand);
            return;
        }

        WantedCodec pick;
        try
        {
            TuneRead read = await tuning.ReadAsync(target, cancellation).ConfigureAwait(false);
            pick = WantedCodecs.Pick(wanted, read.Options.Codecs.Select(codec => codec.Encoding), read.Current.Encoding);
        }
        catch (StreamTuneException error)
        {
            ControlLog.WantedCodecRefused(_log, camera.Id, role, "video", wanted[0], error.Failure);
            return;
        }

        if (pick.Outcome == WantedCodecOutcome.NoneOffered)
        {
            ControlLog.WantedCodecNoneOffered(_log, camera.Id, role, "video");
            return;
        }

        if (pick.Outcome != WantedCodecOutcome.Change)
        {
            return;
        }

        string codec = pick.Codec!;
        try
        {
            // The same set and read-back as a user's change of codec: the camera's other values are kept, and one it would not take
            // with the new codec (a resolution it offers only for the old one) is refused before the camera is asked.
            TuneResult result = await tuning.ApplyAsync(target, new EncoderSettings(Encoding: codec), cancellation).ConfigureAwait(false);
            ControlLog.WantedCodecSet(_log, camera.Id, role, "video", codec, result.Differences.Count, result.RestartExpected);
            Changed(camera, role, "video", codec, result.RestartExpected);
        }
        catch (StreamTuneException error)
        {
            ControlLog.WantedCodecRefused(_log, camera.Id, role, "video", codec, error.Failure);
        }
    }

    /// <summary>Audits a change the wanted settings made, and has the media core connect to the stream again when the camera restarts it.</summary>
    private void Changed(CameraRecord camera, string role, string kind, string codec, bool restart)
    {
        audit.Write(new AuditEntry(
            AuditActions.DeviceChanged,
            "done",
            "system",
            null,
            null,
            camera.Id,
            null,
            $"The server set the {role} stream {kind} of {camera.Name} to {Words(codec)} (wanted camera settings).",
            null));
        if (restart && cameras.BumpRestartGeneration(camera.Id, role) is not null)
        {
            link.Changed();
        }
    }
}
