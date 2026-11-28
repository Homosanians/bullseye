using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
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
    /// <summary>The built-in modules, read once: the ones the box runs.</summary>
    private static readonly Lazy<IReadOnlyList<ModuleManifest>> BuiltinModules = new(() => ModuleRegistry.Builtin().All);

    /// <summary>The configuration from one snapshot of each store: <see cref="CameraStore.ListWithSecrets"/> and <see cref="SettingsStore.Snapshot"/>.</summary>
    /// <param name="version">The configuration version, from 1: the media core refuses 0.</param>
    /// <param name="cameras">Every camera, in the order to send them.</param>
    /// <param name="settings">The stored setting layers.</param>
    /// <param name="generations">Each camera's restart counters (<see cref="CameraStore.RestartGenerations"/>); a camera without one has zero.</param>
    /// <param name="locked">
    /// The span of every clip of every open case (<see cref="CaseStore.AllClipSpans"/>), or null for none. They are merged per camera
    /// (<see cref="CaseRules.LockedRanges"/>) into <c>locked_ranges</c>, every camera's alike: a case is evidence, so the clips of a deleted
    /// camera lock its footage too, as Delete footage keeps them. The caller passes none to a media core that would ignore them.
    /// </param>
    /// <param name="modules">The modules whose tier-2 jobs open a camera's recordings where their switch is on; null for the built-in ones.</param>
    /// <param name="talk">
    /// What each camera's check found of talk (<see cref="CameraStore.AllTalkFacts"/>), or null for none; with <paramref name="profiles"/>,
    /// the talk profiles a maker's API is read from. Each camera's <c>talk</c> is <see cref="TalkTarget"/> of its facts.
    /// </param>
    public static Wire.DesiredConfiguration Build(
        long version,
        IReadOnlyList<StoredCamera> cameras,
        StoredSettings settings,
        IReadOnlyDictionary<string, (ulong Main, ulong Sub)>? generations = null,
        IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)>? locked = null,
        IReadOnlyDictionary<string, TalkFacts>? talk = null,
        TalkProfiles? profiles = null,
        IReadOnlyList<ModuleManifest>? modules = null)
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
            GlobalRetention = Retention(shared, camera: false),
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
            var camera = new Wire.CameraSettings { Id = stored.Camera.Id, UserName = login.StreamUserName, Password = login.StreamPassword, Retention = Retention(own, camera: true) };

            // The interim scope of recorded reads (Phase 1f): a camera any job that reads recordings is on for, as RecordedReadScope lists them
            // (a module's jobs with its catch-up and re-index, the second look). An analysis replay reads under its own grant, without this list.
            // Signed grants replace it (Task 9).
            camera.Tier2Reads = RecordedReadScope.Grants(own, modules ?? BuiltinModules.Value);
            (ulong mainGeneration, ulong subGeneration) = generations is not null && generations.TryGetValue(stored.Camera.Id, out (ulong Main, ulong Sub) found) ? found : (0UL, 0UL);
            camera.Streams.Add(Stream(Wire.StreamRole.Main, login.MainAddress, own.MainSilenceTimeout, records && own.Streams.Includes(StreamRole.Main), mainGeneration, own.Timestamps, own.Audio));
            if (login.SubAddress is { } sub)
            {
                camera.Streams.Add(Stream(Wire.StreamRole.Sub, sub, own.SubSilenceTimeout, records && own.Streams.Includes(StreamRole.Sub), subGeneration, own.Timestamps, own.Audio));
            }

            if (talk is not null && talk.TryGetValue(stored.Camera.Id, out TalkFacts? facts))
            {
                camera.Talk = TalkTarget(stored.Camera, login, facts, profiles);
                if (camera.Talk is not null)
                {
                    camera.Talk.VolumePercent = own.TalkVolume;
                }
            }

            desired.Cameras.Add(camera);
        }

        if (locked is { Count: > 0 })
        {
            // Every camera's clips, a deleted camera's included: a case is evidence, and its footage must never go for space or age while
            // the case is open. The media core keeps a lock of a camera it does not run like any other.
            foreach ((string cameraId, DateTimeOffset start, DateTimeOffset end) in CaseRules.LockedRanges(locked))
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
    /// How the voice of a talk reaches a camera, from what its check found (Phase 1e, talk), or null when it takes none this box can send:
    /// <list type="bullet">
    /// <item>The ONVIF backchannel: the address of the stream that offered it (D14), rtsp:// only (the probe and the backchannel do not speak
    /// RTSP over TLS), in its codec and rate when that is PCMA, PCMU or L16.</item>
    /// <item>A maker's API: the talk profile's path on the camera's own web address, which must be plain http (no certificate pin reaches
    /// the media core), in the profile's codec and rate.</item>
    /// </list>
    /// The login is the camera's ONVIF login, which the check used, and it goes only to the host of the camera's device service: a
    /// camera without one, a stream address on another host, or a profile path that would leave the camera's address has no target.
    /// </summary>
    public static Wire.TalkTarget? TalkTarget(CameraRecord camera, CameraSecret login, TalkFacts facts, TalkProfiles? profiles)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.Supported)
        {
            return null;
        }

        // The ONVIF login goes only to the camera's own address, the host of its device service: a stream address is what the camera
        // reports, and one naming another host never gets the login.
        if (camera.DeviceService is not { } own)
        {
            return null;
        }

        var target = new Wire.TalkTarget { UserName = login.UserName, Password = login.Password };
        if (facts.How == TalkHows.OnvifBackchannel)
        {
            Uri address = facts.Stream == "sub" && login.SubAddress is { } sub ? sub : login.MainAddress;
            if (!string.Equals(address.Scheme, "rtsp", StringComparison.OrdinalIgnoreCase) || !SameHost(address, own) || !TalkCodec(facts.Codec, out string codec))
            {
                return null;
            }

            target.Method = Wire.TalkMethod.OnvifBackchannel;
            target.Address = address.OriginalString;
            target.Codec = codec;
            target.AudioSampleRate = facts.SampleRate ?? 0;
            return target;
        }

        if (facts.How == TalkHows.Vendor
            && profiles?.Named(facts.VendorApi) is { } profile
            && string.Equals(own.Scheme, "http", StringComparison.OrdinalIgnoreCase)
            && TalkProfile.IsPlainPath(profile.Talk.Path)
            && TalkCodec(profile.Codec, out string vendorCodec)
            && new Uri(new Uri(own.GetLeftPart(UriPartial.Authority)), profile.Talk.Path) is { } posted
            && SameHost(posted, own)
            && posted.Port == own.Port
            && string.Equals(posted.Scheme, own.Scheme, StringComparison.OrdinalIgnoreCase))
        {
            target.Method = Wire.TalkMethod.HttpPost;
            target.Address = posted.ToString();
            target.ContentType = profile.Talk.ContentType;
            target.Codec = vendorCodec;
            target.AudioSampleRate = profile.SampleRate;
            return target;
        }

        return null;
    }

    private static bool SameHost(Uri address, Uri own) =>
        string.Equals(address.IdnHost, own.IdnHost, StringComparison.OrdinalIgnoreCase);

    private static bool TalkCodec(string? codec, out string name)
    {
        name = codec?.ToUpperInvariant() switch
        {
            "PCMA" => "PCMA",
            "PCMU" => "PCMU",
            "L16" => "L16",
            _ => string.Empty,
        };
        return name.Length > 0;
    }

    private static Wire.StreamSettings Stream(Wire.StreamRole role, Uri address, TimeSpan silence, bool recorded, ulong generation, CameraTimestamps timestamps, bool audio)
    {
        var stream = new Wire.StreamSettings { Role = role, Address = address.OriginalString, SilenceSeconds = (int)Math.Round(silence.TotalSeconds), Recorded = recorded };
        if (generation > 0)
        {
            // Zero is "absent": a camera never tuned sends what it always sent.
            stream.RestartGeneration = generation;
        }

        // recording.audio, resolved for the camera; only a recorded stream writes audio. Off is "absent", as before (D3).
        // G.726 is recorded as the camera sends it (ms\0E), so D4's fallback never turns it off here. A segment with audio
        // reaches today's player as its video-only view (D19, Task 7).
        stream.RecordAudio = recorded && audio;

        // Auto is "absent" too: a camera that keeps the default sends what it always sent.
        if (timestamps != CameraTimestamps.Auto)
        {
            stream.Timestamps = timestamps == CameraTimestamps.Camera ? Wire.TimestampPolicy.Camera : Wire.TimestampPolicy.Arrival;
        }

        return stream;
    }

    private static Wire.RetentionSettings Retention(EffectiveSettings settings, bool camera)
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

        // The retention grid's cell caps, in hours, under both strategies: an unset cap leaves its field out, which reads as no cap.
        if (settings.RetentionCapRegularHq is { } regularHq)
        {
            retention.CapRegularHqHours = regularHq;
        }

        if (settings.RetentionCapRegularLq is { } regularLq)
        {
            retention.CapRegularLqHours = regularLq;
        }

        if (settings.RetentionCapEventHq is { } eventHq)
        {
            retention.CapEventHqHours = eventHq;
        }

        if (settings.RetentionCapEventLq is { } eventLq)
        {
            retention.CapEventLqHours = eventLq;
        }

        // Every event footage value is sent, whatever the mode, and the media core reads what the mode needs.
        retention.EventMode = settings.RetentionEventMode switch
        {
            RetentionEventMode.Days => Wire.EventFootageMode.Days,
            RetentionEventMode.Share => Wire.EventFootageMode.Share,
            _ => Wire.EventFootageMode.Off,
        };
        retention.EventHqDays = settings.RetentionEventHqDays;
        retention.EventLqDays = settings.RetentionEventLqDays;
        retention.EventSpacePercent = settings.RetentionEventSpacePercent;
        retention.EventQuality = settings.RetentionEventQuality switch
        {
            RetentionEventQuality.High => Wire.EventFootageQuality.High,
            RetentionEventQuality.Low => Wire.EventFootageQuality.Low,
            _ => Wire.EventFootageQuality.Split,
        };
        retention.EventQualityOwn = settings.RetentionEventQualityOwn;
        retention.EventHqPercent = settings.RetentionEventHqShare;

        // D18: unset is the video's retention, which the media core is told by leaving the field out.
        if (settings.AudioRetentionDays is { } audio)
        {
            retention.AudioRetentionDays = audio;
        }

        // Events only, for a camera of the configuration alone: the global retention is what a removed or refused camera's footage ages by,
        // and it has no kept events to keep. The hold is never under the shortest the settings take (a layer saved before that rule) nor
        // under the pre-roll, so an event's pre-roll is always there. Always and Never leave the field out.
        if (camera && settings.Mode == RecordingMode.EventsOnly)
        {
            TimeSpan hold = new[] { settings.HoldWindow, SettingLimits.MinHoldWindow, settings.PreRoll }.Max();
            retention.HoldSeconds = (int)Math.Ceiling(hold.TotalSeconds);
        }

        return retention;
    }
}
