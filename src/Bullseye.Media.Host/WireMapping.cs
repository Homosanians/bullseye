using Bullseye.Media.Domain;
using Bullseye.Media.Retention;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Media.Host;

/// <summary>
/// Between the contract's messages and the core's own types. The control plane is trusted to be the control plane (the
/// connection proved that), not to be right: what it sends is checked before anything is stopped or started.
/// <para>
/// Two kinds of fault, as the core has them. A fault in the part every camera shares (the version, the segment length,
/// the space limit, the global retention) refuses the whole configuration: nothing is changed. A fault in one camera
/// refuses that camera alone, as the core refuses a camera it cannot use: what ran for it runs on, and the rest is
/// applied. The camera rules themselves are the core's (<see cref="CoreRules"/>); this only reads what it is given into
/// the core's types, and refuses here only what cannot even be read into them (an unspecified role, an address that is
/// no address). No problem or reason repeats an address, a user name or a password.
/// </para>
/// </summary>
public static class WireMapping
{
    /// <summary>The range the settings validator enforces too: 2 s to 10 min (decision D28).</summary>
    public const int MinSegmentSeconds = 2;

    public const int MaxSegmentSeconds = 600;

    /// <summary>The times a <see cref="DateTimeOffset"/> can hold, in Unix milliseconds: a locked or event footage range outside them is refused.</summary>
    internal const long MinUnixMs = -62_135_596_800_000;

    internal const long MaxUnixMs = 253_402_300_799_999;

    /// <summary>The ingest driver's own default, for a stream that does not say (<c>silence_seconds</c> absent).</summary>
    public static readonly TimeSpan DefaultSilenceTimeout = TimeSpan.FromSeconds(20);

    /// <summary>What a camera listed in <c>kept_cameras</c> is reported with.</summary>
    public const string KeptReason = "Kept as it ran: the control plane cannot open its login now, so it runs with the settings and the login it had.";

    /// <summary>The highest sample rate a talk is encoded at.</summary>
    private const int MaxTalkSampleRate = 48_000;

    /// <summary>
    /// A camera's talk target, or null when it takes none or the target cannot be used: an unknown method, an address of the wrong
    /// scheme or with a login in it, a codec other than PCMA, PCMU and L16, a rate above 48 kHz. Talk is never a reason to refuse a
    /// camera: recording must not depend on it. An absent rate is 8000.
    /// </summary>
    public static CoreTalk? TalkOf(Wire.TalkTarget? talk)
    {
        if (talk is null)
        {
            return null;
        }

        (CoreTalkMethod method, string scheme)? way = talk.Method switch
        {
            Wire.TalkMethod.OnvifBackchannel => (CoreTalkMethod.Backchannel, "rtsp"),
            Wire.TalkMethod.HttpPost => (CoreTalkMethod.HttpPost, "http"),
            _ => null,
        };
        string? codec = CoreTalk.Codecs.FirstOrDefault(name => string.Equals(name, talk.Codec, StringComparison.OrdinalIgnoreCase));
        int rate = talk.AudioSampleRate == 0 ? 8000 : talk.AudioSampleRate;
        if (way is not { } known
            || codec is null
            || rate is < 1 or > MaxTalkSampleRate
            || !Uri.TryCreate(talk.Address, UriKind.Absolute, out Uri? address)
            || !string.Equals(address.Scheme, known.scheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(address.Host)
            || !string.IsNullOrEmpty(address.UserInfo))
        {
            return null;
        }

        bool login = talk.UserName.Length > 0;
        return new CoreTalk(
            known.method,
            address,
            codec,
            rate,
            known.method == CoreTalkMethod.HttpPost && talk.ContentType.Length > 0 ? talk.ContentType : null,
            login ? talk.UserName : null,
            login ? talk.Password : null)
        {
            VolumePercent = talk.HasVolumePercent && talk.VolumePercent is >= 1 and <= 100 ? talk.VolumePercent : 100,
        };
    }

    /// <summary>Main or sub; null for a role that is not one of them (unspecified, or one this build does not know).</summary>
    public static StreamRole? ToDomain(Wire.StreamRole role) => role switch
    {
        Wire.StreamRole.Main => StreamRole.Main,
        Wire.StreamRole.Sub => StreamRole.Sub,
        _ => null,
    };

    public static Wire.StreamRole ToWire(StreamRole role) => role switch
    {
        StreamRole.Main => Wire.StreamRole.Main,
        StreamRole.Sub => Wire.StreamRole.Sub,
        _ => Wire.StreamRole.Unspecified,
    };

    public static Wire.StreamStatusState ToWire(StreamState state) => state switch
    {
        StreamState.Connecting => Wire.StreamStatusState.Connecting,
        StreamState.Receiving => Wire.StreamStatusState.Receiving,
        StreamState.Reconnecting => Wire.StreamStatusState.Reconnecting,
        StreamState.Stopped => Wire.StreamStatusState.Stopped,
        _ => Wire.StreamStatusState.Unspecified,
    };

    /// <summary>
    /// The event footage set <paramref name="footage"/> sends, or null with the reason in <paramref name="problem"/> when it is
    /// refused whole (<see cref="EventFootageSet.Create"/>). The wire's ends are inclusive, as the planner's are: none is moved.
    /// </summary>
    public static EventFootageSet? ToCore(Wire.EventFootage footage, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(footage);
        EventFootageCamera[] cameras =
        [
            .. footage.Cameras.Select(camera => new EventFootageCamera(
                camera.CameraId,
                [.. camera.StartUnixMs],
                [.. camera.EndUnixMs],
                camera.HasOpenFromUnixMs ? camera.OpenFromUnixMs : null,
                [.. camera.AlertStartUnixMs],
                [.. camera.AlertEndUnixMs],
                camera.HasAlertOpenFromUnixMs ? camera.AlertOpenFromUnixMs : null)),
        ];
        return EventFootageSet.Create(footage.Digest.Span, cameras, out problem);
    }

    /// <summary>
    /// The configuration the core is to run, and the cameras it is not to change (<paramref name="holds"/>: those listed
    /// in <c>kept_cameras</c>, and those that could not be read, refused). <paramref name="problems"/> is not empty when
    /// the whole configuration is refused; then the configuration returned is not to be applied.
    /// </summary>
    public static CoreConfiguration ToCore(Wire.DesiredConfiguration desired, long gopCacheBytes, out IReadOnlyList<string> problems, out IReadOnlyList<CameraHold> holds)
    {
        ArgumentNullException.ThrowIfNull(desired);
        var found = new List<string>();
        if (desired.Version < 1)
        {
            found.Add("The version must be at least 1.");
        }

        if (desired.SegmentSeconds is < MinSegmentSeconds or > MaxSegmentSeconds)
        {
            found.Add($"The segment length must be between {MinSegmentSeconds} and {MaxSegmentSeconds} seconds.");
        }

        if (!(desired.SpaceLimitPercent > 0 && desired.SpaceLimitPercent <= 100))
        {
            found.Add("The space limit must be above 0 and at most 100 percent.");
        }

        if (desired.HasSpaceLimitBytes && desired.SpaceLimitBytes < 1)
        {
            found.Add("The space limit in bytes, when it is set, must be above zero.");
        }

        if (desired.HasWriteQueueBudgetBytes && desired.WriteQueueBudgetBytes < 1)
        {
            found.Add("The write-queue budget, when it is set, must be above zero.");
        }

        if (desired.GlobalRetention is null)
        {
            found.Add("The global retention is missing.");
        }

        List<LockedRange> locked = [];
        if (desired.LockedRanges.Count > CoreRules.MaxLockedRanges)
        {
            found.Add($"At most {CoreRules.MaxLockedRanges} locked ranges may be sent.");
        }
        else
        {
            foreach (Wire.LockedRange range in desired.LockedRanges)
            {
                if (range.StartUnixMs is < MinUnixMs or > MaxUnixMs || range.EndUnixMs is < MinUnixMs or > MaxUnixMs)
                {
                    found.Add("A locked range has a time that is not a time.");
                    break;
                }

                // The wire's end is exclusive; the planner's range is closed, so it ends at the last millisecond locked.
                if (range.EndUnixMs <= range.StartUnixMs)
                {
                    found.Add("A locked range must end after it starts.");
                    break;
                }

                locked.Add(new LockedRange(range.CameraId, DateTimeOffset.FromUnixTimeMilliseconds(range.StartUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(range.EndUnixMs).AddMilliseconds(-1)));
            }

            if (found.Count == 0 && CoreRules.ProblemOfLocks(locked) is { } lockProblem)
            {
                found.Add(lockProblem);
            }
        }

        // The global retention never holds: it is what the footage of a camera that is not configured ages by, and that has no kept events.
        CameraRetention global = Retention(desired.GlobalRetention) with { EventsOnlyHold = null };
        var cameras = new List<CoreCamera>();
        var held = new List<CameraHold>();
        foreach (Wire.CameraSettings camera in desired.Cameras)
        {
            if (Streams(camera.Streams, out string? problem) is { } streams)
            {
                bool login = camera.UserName.Length > 0;
                cameras.Add(new CoreCamera(
                    camera.Id,
                    login ? camera.UserName : null,
                    login ? camera.Password : null,
                    streams,
                    camera.Retention is null ? global : Retention(camera.Retention))
                {
                    Talk = TalkOf(camera.Talk),
                });
            }
            else
            {
                held.Add(new CameraHold(camera.Id, problem!, Refused: true));
            }
        }

        foreach (string id in desired.KeptCameras)
        {
            held.Add(new CameraHold(id, KeptReason, Refused: false));
        }

        problems = found;
        holds = held;
        return new CoreConfiguration(
            desired.Version,
            TimeSpan.FromSeconds(Math.Clamp(desired.SegmentSeconds, MinSegmentSeconds, MaxSegmentSeconds)),
            gopCacheBytes,
            desired.HasWriteQueueBudgetBytes ? desired.WriteQueueBudgetBytes : null,
            desired.SlowDiskPriority switch
            {
                Wire.SlowDiskPriority.ProtectHighQuality => WriteQueuePriority.ProtectHighQuality,
                Wire.SlowDiskPriority.Equal => WriteQueuePriority.Equal,

                // Unspecified, or one this build does not know: the contract says it reads as protecting the low quality stream.
                _ => WriteQueuePriority.ProtectLowQuality,
            },
            desired.SpaceLimitPercent,
            desired.HasSpaceLimitBytes ? desired.SpaceLimitBytes : null,
            global,
            cameras)
        {
            RetentionStrategy = desired.RetentionStrategy == Wire.RetentionStrategy.Space ? RetentionStrategy.Space : RetentionStrategy.Days,

            // Unspecified, or one this build does not know: equal time.
            CameraSharing = desired.CameraSharing == Wire.CameraSharing.EqualSpace ? CameraSharing.EqualSpace : CameraSharing.EqualTime,
            Locked = locked,
            Tier2Cameras = new HashSet<string>(desired.Cameras.Where(camera => camera.Tier2Reads).Select(camera => camera.Id), StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// The streams of a camera or a preview, read into the core's types; null with a <paramref name="problem"/> when one
    /// cannot be read at all. What the core demands of a stream that can be read (a scheme, no login in it, a silence
    /// timeout in range, one stream per role) is the core's to check.
    /// </summary>
    public static IReadOnlyList<CoreStream>? Streams(IEnumerable<Wire.StreamSettings> streams, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var result = new List<CoreStream>();
        foreach (Wire.StreamSettings stream in streams)
        {
            if (ToDomain(stream.Role) is not { } role)
            {
                problem = "The role of a stream must be main or sub.";
                return null;
            }

            string name = role == StreamRole.Main ? "main" : "sub";

            // The address is never repeated in a problem: when it is wrong it may well hold a password.
            if (!Uri.TryCreate(stream.Address, UriKind.Absolute, out Uri? address))
            {
                problem = $"The address of the {name} stream must be an rtsp:// or rtsps:// address.";
                return null;
            }

            TimeSpan silence = stream.HasSilenceSeconds ? TimeSpan.FromSeconds(stream.SilenceSeconds) : DefaultSilenceTimeout;
            result.Add(new CoreStream(role, address, silence, stream.Recorded)
            {
                RestartGeneration = stream.HasRestartGeneration ? stream.RestartGeneration : 0,
                RecordAudio = stream.RecordAudio,
                Timestamps = stream.Timestamps switch
                {
                    Wire.TimestampPolicy.Camera => TimestampPolicy.Camera,
                    Wire.TimestampPolicy.Arrival => TimestampPolicy.Arrival,
                    _ => TimestampPolicy.Auto,
                },
            });
        }

        problem = null;
        return result;
    }

    /// <summary>The days as they are sent: a policy that makes no sense (zero days) is the planner's to refuse, which deletes nothing and says so.</summary>
    private static CameraRetention Retention(Wire.RetentionSettings? retention) => retention is null
        ? CoreConfiguration.DefaultRetention
        : new CameraRetention
        {
            TotalDays = retention.TotalDays,
            Tiered = retention.Tiered,
            HighQualityDays = retention.HasHighQualityDays ? retention.HighQualityDays : null,
            HighQualityShare = retention.HasHighQualityPercent ? retention.HighQualityPercent : RetentionLimits.DefaultHighQualityShare,
            MaxDays = retention.HasMaxDays ? retention.MaxDays : null,
            AudioRetentionDays = retention.HasAudioRetentionDays ? retention.AudioRetentionDays : null,
            EventsOnlyHold = retention.HasHoldSeconds ? TimeSpan.FromSeconds(retention.HoldSeconds) : null,
            EventMode = EventModeOf(retention),
            EventHighQualityDays = retention.HasEventHqDays ? retention.EventHqDays : OldEventDays(retention),
            EventLowQualityDays = retention.HasEventLqDays ? retention.EventLqDays : OldEventDays(retention),
            EventSpacePercent = retention.HasEventSpacePercent ? retention.EventSpacePercent : RetentionLimits.DefaultEventSpacePercent,
            EventQuality = retention.EventQuality switch
            {
                Wire.EventFootageQuality.High => EventFootageQuality.High,
                Wire.EventFootageQuality.Low => EventFootageQuality.Low,
                _ => EventFootageQuality.Split,
            },
            EventQualityOwn = retention.EventQualityOwn,
            EventHighQualityShare = retention.HasEventHqPercent ? retention.EventHqPercent : RetentionLimits.DefaultHighQualityShare,

            // Unspecified, or one this build does not know: by space, as a sender that predates the field meant.
            QualitySplit = retention.QualitySplit == Wire.QualitySplit.Time ? QualitySplit.Time : QualitySplit.Space,

            // Absent is no cap, as a sender that predates the fields meant. A cap that makes no sense is sent on as it is, never
            // clamped or dropped: the planner refuses it, deletes nothing and names it.
            RegularHighQualityCap = retention.HasCapRegularHqHours ? CapHours(retention.CapRegularHqHours) : null,
            RegularLowQualityCap = retention.HasCapRegularLqHours ? CapHours(retention.CapRegularLqHours) : null,
            EventHighQualityCap = retention.HasCapEventHqHours ? CapHours(retention.CapEventHqHours) : null,
            EventLowQualityCap = retention.HasCapEventLqHours ? CapHours(retention.CapEventLqHours) : null,
        };

    /// <summary>
    /// A cap's hours as a time span. Hours beyond what a time span holds become its bound, still far outside the caps the planner takes,
    /// so the policy is refused rather than the whole configuration failing to map.
    /// </summary>
    private static TimeSpan CapHours(int hours) =>
        Math.Abs((long)hours) > (long)TimeSpan.MaxValue.TotalHours ? (hours < 0 ? TimeSpan.MinValue : TimeSpan.MaxValue) : TimeSpan.FromHours(hours);

    /// <summary>
    /// The event mode. Unspecified, or one this build does not know, is a sender that predates it: its event days are the days mode,
    /// and without them it is off. Its alert days and event share are not read.
    /// </summary>
    private static EventFootageMode EventModeOf(Wire.RetentionSettings retention) => retention.EventMode switch
    {
        Wire.EventFootageMode.Off => EventFootageMode.Off,
        Wire.EventFootageMode.Days => EventFootageMode.Days,
        Wire.EventFootageMode.Share => EventFootageMode.Share,
        _ => retention.HasEventDays ? EventFootageMode.Days : EventFootageMode.Off,
    };

    private static double OldEventDays(Wire.RetentionSettings retention) =>
        retention.EventMode is not (Wire.EventFootageMode.Off or Wire.EventFootageMode.Days or Wire.EventFootageMode.Share) && retention.HasEventDays
            ? retention.EventDays
            : RetentionLimits.DefaultEventDays;
}
