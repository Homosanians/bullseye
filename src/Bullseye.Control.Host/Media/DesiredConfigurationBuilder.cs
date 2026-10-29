using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// The whole configuration the media core should run, from what the control plane stores: every
/// camera with its login and stream addresses, and its settings with every layer applied
/// (built-in defaults, global, the camera's overrides). A pure function, so every combination is
/// tested without a media core.
/// <para>
/// A camera whose login cannot be opened (<see cref="StoredCamera.NeedsLogin"/>) cannot be described,
/// so it is listed in <c>kept_cameras</c> instead of <c>cameras</c>: the media core keeps it running
/// exactly as it runs, with the login it last had, and stops nothing for it.
/// </para>
/// <para>
/// The result holds camera passwords. It is handed to the media core and to nothing else: never to
/// a logger, an exception message or a string (see the header of <c>media_core.proto</c>).
/// </para>
/// </summary>
public static class DesiredConfigurationBuilder
{
    /// <summary>The configuration from one snapshot of each store: <see cref="CameraStore.ListWithSecrets"/> and <see cref="SettingsStore.Snapshot"/>.</summary>
    /// <param name="version">The configuration version, from 1: the media core refuses 0.</param>
    /// <param name="cameras">Every camera, in the order to send them.</param>
    /// <param name="settings">The stored setting layers.</param>
    /// <param name="generations">Each camera's restart counters (<see cref="CameraStore.RestartGenerations"/>); a camera without one has zero.</param>
    /// <param name="locked">
    /// The span of every clip of every open case (<see cref="CaseStore.AllClipSpans"/>), or null for none. They are merged per camera
    /// (<see cref="CaseRules.LockedRanges"/>) into <c>locked_ranges</c>; a camera that is not stored is left out, since its footage is
    /// kept or not by the media core's rules for footage of removed cameras. The caller passes none to a media core that would ignore them.
    /// </param>
    public static Wire.DesiredConfiguration Build(long version, IReadOnlyList<StoredCamera> cameras, StoredSettings settings, IReadOnlyDictionary<string, (ulong Main, ulong Sub)>? generations = null, IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)>? locked = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(settings);
        EffectiveSettings shared = settings.ResolveGlobal().Settings;
        var desired = new Wire.DesiredConfiguration
        {
            Version = version,
            ContractRevision = Wire.ContractRevision.Current,
            SegmentSeconds = (int)Math.Round(shared.SegmentLength.TotalSeconds),
            SlowDiskPriority = shared.SlowDiskPriority switch
            {
                SlowDiskPriority.ProtectHighQuality => Wire.SlowDiskPriority.ProtectHighQuality,
                SlowDiskPriority.Equal => Wire.SlowDiskPriority.Equal,
                _ => Wire.SlowDiskPriority.ProtectLowQuality,
            },
            SpaceLimitPercent = shared.SpaceLimitPercent,
            GlobalRetention = Retention(shared),
            RetentionStrategy = shared.RetentionStrategy == RetentionStrategy.Days ? Wire.RetentionStrategy.Days : Wire.RetentionStrategy.Space,
            CameraSharing = shared.RetentionCameraSharing == RetentionCameraSharing.EqualSpace ? Wire.CameraSharing.EqualSpace : Wire.CameraSharing.EqualTime,
        };
        if (shared.SpaceLimitBytes is { } limit)
        {
            desired.SpaceLimitBytes = limit;
        }

        if (shared.WriteQueueBudgetBytes is { } budget)
        {
            desired.WriteQueueBudgetBytes = budget;
        }

        foreach (StoredCamera stored in cameras)
        {
            if (stored.Secret is not { } login)
            {
                desired.KeptCameras.Add(stored.Camera.Id);
                continue;
            }

            EffectiveSettings own = settings.Resolve(stored.Camera.Id).Settings;
            bool records = own.Mode != RecordingMode.Never;
            var camera = new Wire.CameraSettings { Id = stored.Camera.Id, UserName = login.StreamUserName, Password = login.StreamPassword, Retention = Retention(own) };
            (ulong mainGeneration, ulong subGeneration) = generations is not null && generations.TryGetValue(stored.Camera.Id, out (ulong Main, ulong Sub) found) ? found : (0UL, 0UL);
            camera.Streams.Add(Stream(Wire.StreamRole.Main, login.MainAddress, own.MainSilenceTimeout, records && own.Streams.Includes(StreamRole.Main), mainGeneration, own.Timestamps, own.Audio));
            if (login.SubAddress is { } sub)
            {
                camera.Streams.Add(Stream(Wire.StreamRole.Sub, sub, own.SubSilenceTimeout, records && own.Streams.Includes(StreamRole.Sub), subGeneration, own.Timestamps, own.Audio));
            }

            desired.Cameras.Add(camera);
        }

        if (locked is { Count: > 0 })
        {
            // A camera kept as it runs is stored too: only an id the control plane does not have at all is left out. So the spans of a
            // deleted camera are not locked (the Task 18 brief's rule): its footage ages out under the media core's rules for removed cameras.
            HashSet<string> stored = [.. cameras.Select(camera => camera.Camera.Id)];
            foreach ((string cameraId, DateTimeOffset start, DateTimeOffset end) in CaseRules.LockedRanges(locked.Where(span => stored.Contains(span.CameraId))))
            {
                desired.LockedRanges.Add(new Wire.LockedRange { CameraId = cameraId, StartUnixMs = start.ToUnixTimeMilliseconds(), EndUnixMs = end.ToUnixTimeMilliseconds() });
            }
        }

        return desired;
    }

    /// <summary>
    /// The same from cameras and a way to open each one's secret; a secret that does not open
    /// (<see cref="SecretBoxException"/>) or is not there (<see cref="KeyNotFoundException"/>) is kept as it runs.
    /// </summary>
    public static Wire.DesiredConfiguration Build(
        long version,
        IReadOnlyList<CameraRecord> cameras,
        Func<string, CameraSecret> secret,
        SettingsLayer global,
        IReadOnlyDictionary<string, SettingsLayer> cameraLayers)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(cameraLayers);
        var stored = new List<StoredCamera>(cameras.Count);
        foreach (CameraRecord camera in cameras)
        {
            CameraSecret? login;
            try
            {
                login = secret(camera.Id);
            }
            catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
            {
                login = null;
            }

            stored.Add(new StoredCamera(camera, login));
        }

        return Build(version, stored, new StoredSettings(global, cameraLayers, [], new Dictionary<string, long>()));
    }

    /// <summary>
    /// False until the playback views of a recorded segment (D19) can serve a segment with audio as video only: the player
    /// of today is handed the file as it is, and a muxed one may be refused. Until then no stream is told to record audio,
    /// whatever <c>recording.audio</c> resolves to; the media core records it when told, and is tested so.
    /// </summary>
    // Phase 1e Task 7 removes this guard.
    internal const bool RecordedAudioServable = false;

    private static Wire.StreamSettings Stream(Wire.StreamRole role, Uri address, TimeSpan silence, bool recorded, ulong generation, CameraTimestamps timestamps, bool audio)
    {
        var stream = new Wire.StreamSettings { Role = role, Address = address.OriginalString, SilenceSeconds = (int)Math.Round(silence.TotalSeconds), Recorded = recorded };
        if (generation > 0)
        {
            // Zero is "absent": a camera never tuned sends what it always sent.
            stream.RestartGeneration = generation;
        }

        // recording.audio, resolved for the camera; only a recorded stream writes audio. Off is "absent", as before (D3).
        // G.726 is recorded as the camera sends it (ms\0E), so D4's fallback never turns it off here.
        stream.RecordAudio = RecordedAudioServable && recorded && audio;

        // Auto is "absent" too: a camera that keeps the default sends what it always sent.
        if (timestamps != CameraTimestamps.Auto)
        {
            stream.Timestamps = timestamps == CameraTimestamps.Camera ? Wire.TimestampPolicy.Camera : Wire.TimestampPolicy.Arrival;
        }

        return stream;
    }

    private static Wire.RetentionSettings Retention(EffectiveSettings settings)
    {
        var retention = new Wire.RetentionSettings { TotalDays = settings.RetentionTotalDays, Tiered = settings.RetentionTiered };
        if (settings.RetentionTiered)
        {
            retention.HighQualityDays = settings.RetentionHighQualityDays;
        }

        retention.HighQualityPercent = settings.RetentionHighQualityShare;
        retention.QualitySplit = settings.RetentionQualitySplit == RetentionQualitySplit.Space ? Wire.QualitySplit.Space : Wire.QualitySplit.Time;
        if (settings.RetentionMaxDays is { } cap)
        {
            retention.MaxDays = cap;
        }

        if (settings.RetentionEventDays is { } days)
        {
            retention.EventDays = days;
        }

        return retention;
    }
}
