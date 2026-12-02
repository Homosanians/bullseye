using System.Runtime.InteropServices;
using System.Text.Json;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;
using Bullseye.Security;

namespace Bullseye.Media.Host;

/// <summary>
/// The configuration the media core runs, kept so that after a restart it records before the control plane has
/// connected, or without it (a storage decision). The file holds camera passwords and addresses, so it is sealed whole with the
/// media core's own key under <see cref="SecretPurposes.AppliedConfiguration"/>. A file that does not open, or that opens
/// and cannot be run, is treated as absent and said so; the control plane's next push replaces it.
/// <para>
/// Saving writes a new file beside the old one, flushes it to the disk and moves it over the old one, so a kill or a
/// power cut in between leaves one of the two whole. Not safe for two savers at once: the caller keeps saves apart.
/// </para>
/// </summary>
public sealed class AppliedConfigurationFile
{
    public const string FileName = "media-config.bin";

    /// <summary>The layout of the sealed content. A file of another one (a newer release's) loads as unreadable.</summary>
    public const int Format = 1;

    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions Json = new() { RespectRequiredConstructorParameters = true };

    private readonly string _path;
    private readonly SecretBox _box;

    /// <param name="path">The file; its directory is made when it is missing.</param>
    /// <param name="box">The media core's box, made with <see cref="SecretPurposes.AppliedConfiguration"/>.</param>
    /// <param name="logger">Where a skipped sync of the directory is said, at Debug; null says nothing.</param>
    public AppliedConfigurationFile(string path, SecretBox box, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(box);
        _path = Path.GetFullPath(path);
        _box = box;
        _logger = logger;
    }

    private readonly ILogger? _logger;

    public string FilePath => _path;

    /// <exception cref="IOException">The file could not be written; the one before, if any, is as it was.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public void Save(CoreConfiguration configuration) => Save(configuration, []);

    /// <summary>
    /// Saves <paramref name="configuration"/> with what runs for each of its cameras (<see cref="MediaCore.Snapshot"/>):
    /// the version each one's settings came from and why one was kept or refused, so a core started from the file says the same.
    /// </summary>
    /// <exception cref="IOException">The file could not be written; the one before, if any, is as it was.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public void Save(CoreConfiguration configuration, IReadOnlyList<AppliedCamera> cameras)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(cameras);
        var model = new Model(
            Format,
            configuration.Version,
            configuration.SegmentLength.Ticks,
            configuration.GopCacheBytes,
            configuration.WriteQueueBudgetBytes,
            configuration.SlowDiskPriority,
            configuration.SpaceLimitPercent,
            configuration.SpaceLimitBytes,
            RetentionModel.Of(configuration.GlobalRetention),
            [.. configuration.Cameras.Select(camera => new CameraModel(
                camera.Id,
                camera.UserName,
                camera.Password,
                [.. camera.Streams.Select(stream => new StreamModel(stream.Role, stream.Address.OriginalString, stream.SilenceTimeout.Ticks, stream.Recorded, stream.Timestamps, stream.RecordAudio ? true : null))],
                RetentionModel.Of(camera.Retention),
                TalkModel.Of(camera.Talk)))],
            [.. cameras.Select(camera => new CameraStateModel(camera.CameraId, camera.RunsVersion, camera.RefusedReason))],
            configuration.RetentionStrategy,
            configuration.CameraSharing,
            [.. configuration.Locked.Select(range => new LockedModel(range.CameraId, range.StartUtc.ToUnixTimeMilliseconds(), range.EndUtc.ToUnixTimeMilliseconds()))]);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(model, Json);
        byte[] sealedBytes;
        try
        {
            sealedBytes = _box.Seal(plain, []);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
        }

        string directory = Path.GetDirectoryName(_path)!;
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            // The data directory is the owner's alone, as the control plane's is; the file is sealed, and owner-only too.
            Directory.CreateDirectory(directory, OwnerOnlyDirectory);
            options.UnixCreateMode = OwnerOnlyFile;
        }

        string temporary = _path + ".new";
        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(sealedBytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
        SyncDirectory(directory, _logger);
    }

    /// <summary>
    /// On Unix, has the directory's entry for the moved file reach the disk, so a power cut right after a save does not
    /// bring the older file back. .NET cannot open a directory for this, so it is libc's <c>open</c> and <c>fsync</c>; a
    /// failure there is let be (the file itself is on the disk, and the older one is whole). Windows makes the move durable itself.
    /// </summary>
    internal static void SyncDirectory(string directory, ILogger? logger)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            // The path as C wants it: UTF-8, ended by a zero byte. Flags 0: read only, which a directory may be opened as.
            int descriptor = Native.Open(System.Text.Encoding.UTF8.GetBytes(directory + "\0"), 0);
            if (descriptor >= 0)
            {
                _ = Native.Fsync(descriptor);
                _ = Native.Close(descriptor);
            }
            else if (logger is not null)
            {
                int error = Marshal.GetLastPInvokeError();
                HostLog.DirectorySyncSkipped(logger, directory, "the directory could not be opened", error);
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // A libc without these: the save stands without it.
            if (logger is not null)
            {
                HostLog.DirectorySyncSkipped(logger, directory, "this system's C library has no open or fsync", 0);
            }
        }
    }

    private static class Native
    {
        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern int Open(byte[] path, int flags);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern int Fsync(int descriptor);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern int Close(int descriptor);
    }

    /// <summary>The configuration saved last; null when there is none or it cannot be used. Never throws.</summary>
    public CoreConfiguration? Load() => Load(out _);

    /// <summary>
    /// The configuration saved last; null when there is none (<paramref name="unreadable"/> false) or when the file is there
    /// and cannot be used (true): another key, damaged, cut short, or a configuration the core would refuse whole.
    /// </summary>
    public CoreConfiguration? Load(out bool unreadable) => Load(out unreadable, out _);

    /// <summary>As <see cref="Load(out bool)"/>, with what was saved of each camera: empty when nothing was, or the file is unreadable.</summary>
    public CoreConfiguration? Load(out bool unreadable, out IReadOnlyList<AppliedCamera> cameras)
    {
        unreadable = false;
        cameras = [];
        byte[]? plain = null;
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            plain = _box.Open(File.ReadAllBytes(_path), []);
            if (JsonSerializer.Deserialize<Model>(plain, Json) is { Format: Format } model && ToCore(model) is { } configuration && CoreRules.ProblemOf(configuration) is null)
            {
                cameras = [.. (model.States ?? []).Where(state => state?.Id is not null).Select(state => new AppliedCamera(state.Id, state.RunsVersion, state.Reason))];
                return configuration;
            }
        }
        catch (Exception error) when (error is SecretBoxException or JsonException or IOException or UnauthorizedAccessException or UriFormatException or ArgumentException or OverflowException or NotSupportedException)
        {
            // Below: what cannot be used is not there.
        }
        finally
        {
            if (plain is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);
            }
        }

        unreadable = true;
        return null;
    }

    private static CoreConfiguration? ToCore(Model model)
    {
        if (model.Locked is not null && model.Locked.Exists(range => range?.CameraId is null))
        {
            // A lock without a camera cannot be honoured, and dropping it would let its footage go: the file is unusable.
            return null;
        }

        if (model.Cameras is null || model.GlobalRetention is null || model.Cameras.Exists(camera => camera?.Streams is null || camera.Retention is null || camera.Id is null || camera.Streams.Exists(stream => stream?.Address is null)))
        {
            return null;
        }

        return new CoreConfiguration(
            model.Version,
            TimeSpan.FromTicks(model.SegmentTicks),
            model.GopCacheBytes,
            model.WriteQueueBudgetBytes,
            model.SlowDiskPriority,
            model.SpaceLimitPercent,
            model.SpaceLimitBytes,
            model.GlobalRetention.ToRetention(),
            [.. model.Cameras.Select(camera => new CoreCamera(
                camera.Id,
                camera.UserName,
                camera.Password,
                [.. camera.Streams.Select(stream => new CoreStream(stream.Role, new Uri(stream.Address, UriKind.Absolute), TimeSpan.FromTicks(stream.SilenceTicks), stream.Recorded) { Timestamps = stream.Timestamps ?? TimestampPolicy.Auto, RecordAudio = stream.RecordAudio ?? false })],
                camera.Retention.ToRetention())
            {
                // A file saved before talk existed has none: the camera takes no talk until the control plane says otherwise.
                Talk = camera.Talk?.ToTalk(),
            })])
        {
            // A file saved before the strategy existed has none: it was deleting by days.
            RetentionStrategy = model.Strategy ?? RetentionStrategy.Days,
            CameraSharing = model.Sharing ?? CameraSharing.EqualTime,

            // A file saved before locks existed has none.
            Locked = [.. (model.Locked ?? []).Select(range => new LockedRange(range.CameraId, DateTimeOffset.FromUnixTimeMilliseconds(range.StartMs), DateTimeOffset.FromUnixTimeMilliseconds(range.EndMs)))],
        };
    }

    private sealed record Model(
        int Format,
        long Version,
        long SegmentTicks,
        long GopCacheBytes,
        long? WriteQueueBudgetBytes,
        WriteQueuePriority SlowDiskPriority,
        double SpaceLimitPercent,
        long? SpaceLimitBytes,
        RetentionModel GlobalRetention,
        List<CameraModel> Cameras,
        List<CameraStateModel>? States,
        RetentionStrategy? Strategy = null,
        CameraSharing? Sharing = null,
        List<LockedModel>? Locked = null);

    private sealed record LockedModel(string CameraId, long StartMs, long EndMs);

    private sealed record CameraStateModel(string Id, long? RunsVersion, string? Reason);

    private sealed record CameraModel(string Id, string? UserName, string? Password, List<StreamModel> Streams, RetentionModel Retention, TalkModel? Talk = null);

    /// <summary>A camera's talk target as saved, login included: the file is sealed. One that does not read back is dropped, never the camera.</summary>
    private sealed record TalkModel(CoreTalkMethod Method, string Address, string Codec, int SampleRate, string? ContentType, string? UserName, string? Password, double? VolumePercent = null)
    {
        public static TalkModel? Of(CoreTalk? talk) =>
            talk is null ? null : new(talk.Method, talk.Address.OriginalString, talk.Codec, talk.SampleRate, talk.ContentType, talk.UserName, talk.Password, talk.VolumePercent);

        public CoreTalk? ToTalk() =>
            Enum.IsDefined(Method) && Uri.TryCreate(Address, UriKind.Absolute, out Uri? address) && CoreTalk.Codecs.Contains(Codec) && SampleRate > 0
                ? new CoreTalk(Method, address, Codec, SampleRate, ContentType, UserName, Password)
                {
                    VolumePercent = VolumePercent is >= 1 and <= 100 ? VolumePercent.Value : 100,
                }
                : null;
    }

    /// <summary>
    /// A camera's retention as saved. The members added after the first format are nullable: a file that lacks them loads with the
    /// default of the sender that predates them (a split by space, as the wire says), not the default of today's record.
    /// <para>
    /// A file saved before the event footage mode has no event mode: its event days, when it has them, become the days mode with both streams'
    /// days equal to them, and without them the mode is off, as the control plane's own migration does with the stored setting. Its
    /// alert days and event share are dropped (they are no longer settings). A file of this format writes no event days.
    /// </para>
    /// </summary>
    private sealed record RetentionModel(
        double TotalDays,
        bool Tiered,
        double? HighQualityDays,
        double? EventDays = null,
        int? HighQualityShare = null,
        double? MaxDays = null,
        QualitySplit? QualitySplit = null,
        double? AudioRetentionDays = null,
        EventFootageMode? EventMode = null,
        double? EventHqDays = null,
        double? EventLqDays = null,
        int? EventSpacePercent = null,
        EventFootageQuality? EventQuality = null,
        bool? EventQualityOwn = null,
        int? EventHqShare = null,
        long? EventsOnlyHoldTicks = null,
        long? EventsOnlySinceMs = null,
        long? CapRegularHqTicks = null,
        long? CapRegularLqTicks = null,
        long? CapEventHqTicks = null,
        long? CapEventLqTicks = null)
    {
        public static RetentionModel Of(CameraRetention retention) => new(
            retention.TotalDays,
            retention.Tiered,
            retention.HighQualityDays,
            EventDays: null,
            retention.HighQualityShare,
            retention.MaxDays,
            retention.QualitySplit,
            retention.AudioRetentionDays,
            retention.EventMode,
            retention.EventHighQualityDays,
            retention.EventLowQualityDays,
            retention.EventSpacePercent,
            retention.EventQuality,
            retention.EventQualityOwn,
            retention.EventHighQualityShare,
            retention.EventsOnlyHold?.Ticks,
            retention.EventsOnlySince?.ToUnixTimeMilliseconds(),
            retention.RegularHighQualityCap?.Ticks,
            retention.RegularLowQualityCap?.Ticks,
            retention.EventHighQualityCap?.Ticks,
            retention.EventLowQualityCap?.Ticks);

        public CameraRetention ToRetention()
        {
            // Saved before the event mode: the event days are the days mode, both streams alike.
            EventFootageMode mode = EventMode ?? (EventDays is null ? EventFootageMode.Off : EventFootageMode.Days);
            return new CameraRetention
            {
                TotalDays = TotalDays,
                Tiered = Tiered,
                HighQualityDays = HighQualityDays,
                HighQualityShare = HighQualityShare ?? RetentionLimits.DefaultHighQualityShare,
                MaxDays = MaxDays,
                QualitySplit = QualitySplit ?? Bullseye.Media.Retention.QualitySplit.Space,
                AudioRetentionDays = AudioRetentionDays,
                EventMode = mode,
                EventHighQualityDays = EventHqDays ?? EventDays ?? RetentionLimits.DefaultEventDays,
                EventLowQualityDays = EventLqDays ?? EventDays ?? RetentionLimits.DefaultEventDays,
                EventSpacePercent = EventSpacePercent ?? RetentionLimits.DefaultEventSpacePercent,
                EventQuality = EventQuality ?? EventFootageQuality.Split,
                EventQualityOwn = EventQualityOwn ?? false,
                EventHighQualityShare = EventHqShare ?? RetentionLimits.DefaultHighQualityShare,
                EventsOnlyHold = EventsOnlyHoldTicks is { } hold ? TimeSpan.FromTicks(hold) : null,
                EventsOnlySince = EventsOnlySinceMs is { } since ? DateTimeOffset.FromUnixTimeMilliseconds(since) : null,

                // Saved before the cell caps: no cap, which is what that build kept by.
                RegularHighQualityCap = Cap(CapRegularHqTicks),
                RegularLowQualityCap = Cap(CapRegularLqTicks),
                EventHighQualityCap = Cap(CapEventHqTicks),
                EventLowQualityCap = Cap(CapEventLqTicks),
            };

            static TimeSpan? Cap(long? ticks) => ticks is { } t ? TimeSpan.FromTicks(t) : null;
        }
    }

    // A file saved before the setting existed has none: it was reading the camera's timestamps as they came, which Auto does until a clock is found off.
    private sealed record StreamModel(StreamRole Role, string Address, long SilenceTicks, bool Recorded, TimestampPolicy? Timestamps = null, bool? RecordAudio = null);
}
