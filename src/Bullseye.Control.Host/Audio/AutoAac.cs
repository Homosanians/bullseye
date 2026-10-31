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
/// Reads a camera's audio facts over ONVIF and keeps them (at adoption and at each refresh), and, when <c>audio.auto_aac</c> is on for the
/// camera, does the "AAC recommended" click itself (D11): only for a stream that is on and offers AAC. It never turns audio on. Each
/// automatic switch is audited, raises the stream's restart counter and pushes the configuration, as a user's change does.
/// </summary>
public sealed class AutoAac(CameraStore cameras, SettingsStore settings, AudioFactsReader reader, MediaLink link, IAuditLog audit, ILoggerFactory loggers, TimeProvider time, TalkCheck? talk = null)
{
    /// <summary>The longest the read (and switch) after an adoption may take; it never fails the adoption.</summary>
    public static readonly TimeSpan AdoptionLimit = TimeSpan.FromSeconds(15);

    private readonly ILogger _log = loggers.CreateLogger(ControlLog.AdoptionCategory);

    /// <summary>The change auto-AAC makes to a stream: AAC (its rates made whole against the options when written), or null when it leaves the stream alone.</summary>
    public static AudioEncoderSettings? Plan(StreamAudioFacts stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.RecommendAac ? new AudioEncoderSettings("AAC", null, null) : null;
    }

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
            if (settings.Resolve(cameraId).Settings.AutoAac)
            {
                foreach ((string role, string profile) in roles.Each())
                {
                    if (facts.For(role) is not { } stream || Plan(stream) is not { } wanted)
                    {
                        continue;
                    }

                    facts = facts.With(await SwitchAsync(camera, new TuneTarget(deviceService, secret.UserName, secret.Password, profile), stream, wanted, cancellation).ConfigureAwait(false));
                }
            }

            // Phase 1e, talk: whether the camera can play the voice, and how. A read: the camera plays nothing.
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

    private async Task<StreamAudioFacts> SwitchAsync(CameraRecord camera, TuneTarget target, StreamAudioFacts stream, AudioEncoderSettings wanted, CancellationToken cancellation)
    {
        try
        {
            // Never turns audio on. Once the set is sent, the read-back runs on its own bound (AudioConfig), and the audit, the restart
            // counter and the facts below take no cancellation: a change the camera took is always recorded.
            AudioApplied applied = await reader.ApplyAsync(target, wanted, cancellation, allowTurnOn: false).ConfigureAwait(false);
            ControlLog.AudioSwitchedToAac(_log, camera.Id, stream.Role, applied.Differences.Count, applied.RestartExpected);
            audit.Write(new AuditEntry(
                AuditActions.DeviceChanged,
                "done",
                "system",
                null,
                null,
                camera.Id,
                null,
                $"The server switched the {stream.Role} stream audio of {camera.Name} to AAC (automatic AAC is on).",
                null));
            if (applied.RestartExpected && cameras.BumpRestartGeneration(camera.Id, stream.Role) is not null)
            {
                link.Changed();
            }

            return stream with { Current = applied.ReadBack ?? applied.Asked };
        }
        catch (StreamTuneException error)
        {
            ControlLog.AudioSwitchRefused(_log, camera.Id, stream.Role, error.Failure);
            return stream;
        }
    }
}
