using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Security;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

public sealed class AppliedConfigurationFileTests : IDisposable
{
    private const string Password = "a-password-nobody-else-uses";

    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly TempDirectory _directory = new();

    private string FilePath => Path.Combine(_directory.Path, "data", AppliedConfigurationFile.FileName);

    public void Dispose() => _directory.Dispose();

    private AppliedConfigurationFile File(byte[]? key = null, string purpose = SecretPurposes.AppliedConfiguration) =>
        new(FilePath, new SecretBox(key ?? Key, purpose));

    internal static CoreConfiguration Sample() => CoreConfiguration.Empty with
    {
        Version = 12,
        SegmentLength = TimeSpan.FromSeconds(30),
        WriteQueueBudgetBytes = 200_000_000,
        SlowDiskPriority = WriteQueuePriority.Equal,
        SpaceLimitPercent = 80,
        SpaceLimitBytes = 5_000_000_000,
        GlobalRetention = CoreConfiguration.DefaultRetention with { TotalDays = 14 },
        Cameras =
        [
            new CoreCamera(
                "gate",
                "viewer",
                Password,
                [
                    new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.10:554/main?channel=1"), TimeSpan.FromSeconds(40), Recorded: true) { Timestamps = TimestampPolicy.Camera },
                    new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.10:554/sub"), TimeSpan.FromMilliseconds(20_500), Recorded: false) { Timestamps = TimestampPolicy.Arrival },
                ],
                CoreConfiguration.DefaultRetention with { TotalDays = 30, Tiered = true, HighQualityDays = 7, EventMode = EventFootageMode.Days, EventHighQualityDays = 90, EventLowQualityDays = 60 }),
            new CoreCamera("yard", null, null, [new CoreStream(StreamRole.Main, new Uri("rtsps://192.0.2.11/live"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention),
        ],
    };

    [Fact]
    public void What_was_saved_is_loaded_again_whole_and_the_file_shows_no_password_and_no_address()
    {
        AppliedConfigurationFile file = File();
        CoreConfiguration saved = Sample();

        file.Save(saved);
        CoreConfiguration loaded = file.Load(out bool unreadable)!;

        Assert.False(unreadable);
        IReadOnlySet<string> none = new HashSet<string>();
        Assert.Equal(saved with { Cameras = [], Locked = [], Tier2Cameras = none }, loaded with { Cameras = [], Locked = [], Tier2Cameras = none });
        Assert.Equal(saved.Tier2Cameras.Order(), loaded.Tier2Cameras.Order());
        Assert.Empty(loaded.Locked);
        Assert.Equal(saved.Cameras.Count, loaded.Cameras.Count);
        for (int i = 0; i < saved.Cameras.Count; i++)
        {
            CoreCamera before = saved.Cameras[i];
            CoreCamera after = loaded.Cameras[i];
            Assert.Equal((before.Id, before.UserName, before.Password), (after.Id, after.UserName, after.Password));
            Assert.Equal(before.Streams, after.Streams);
            Assert.Equal(before.Retention, after.Retention);
        }

        string onDisk = Encoding.Latin1.GetString(System.IO.File.ReadAllBytes(FilePath));
        Assert.DoesNotContain(Password, onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", onDisk, StringComparison.Ordinal);
    }

    [Fact]
    public void What_runs_for_each_camera_is_saved_and_loaded_with_the_configuration()
    {
        AppliedConfigurationFile file = File();
        AppliedCamera[] cameras = [new("gate", 9, "kept for a reason."), new("ghost", null, "refused for a reason."), new("yard", 12, null)];

        file.Save(Sample(), cameras);
        file.Load(out bool unreadable, out IReadOnlyList<AppliedCamera> loaded);

        Assert.False(unreadable);
        Assert.Equal(cameras, loaded);
        file.Save(Sample());
        file.Load(out _, out IReadOnlyList<AppliedCamera> none);
        Assert.Empty(none);
    }

    [Fact]
    public void A_cameras_talk_target_survives_a_restart_and_the_file_shows_no_talk_login()
    {
        AppliedConfigurationFile file = File();
        CoreConfiguration sample = Sample();
        var talk = new CoreTalk(CoreTalkMethod.HttpPost, new Uri("http://192.0.2.10/cgi-bin/audio.cgi?action=postAudio&channel=1"), "PCMA", 8000, "Audio/G.711A", "talker", Password);
        CoreConfiguration saved = sample with { Cameras = [new CoreCamera("gate", null, null, sample.Cameras[0].Streams, sample.Cameras[0].Retention) { Talk = talk }, sample.Cameras[1]] };

        file.Save(saved);
        CoreConfiguration loaded = file.Load(out bool unreadable)!;

        Assert.False(unreadable);
        Assert.True(talk.SameAs(loaded.Cameras[0].Talk));
        Assert.Null(loaded.Cameras[1].Talk);
        string text = Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(FilePath));
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.DoesNotContain("audio.cgi", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Locked_ranges_survive_a_restart()
    {
        AppliedConfigurationFile file = File();
        var first = new Bullseye.Media.Retention.LockedRange("gate", new DateTimeOffset(2026, 10, 12, 8, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 12, 8, 35, 0, TimeSpan.Zero));
        var second = new Bullseye.Media.Retention.LockedRange("yard", DateTimeOffset.FromUnixTimeMilliseconds(1_760_000_000_123), DateTimeOffset.FromUnixTimeMilliseconds(1_760_000_060_456));

        file.Save(Sample() with { Locked = [first, second] });
        CoreConfiguration loaded = file.Load(out bool unreadable)!;

        Assert.False(unreadable);
        Assert.Equal([first, second], loaded.Locked);
    }

    [Fact]
    public void The_retention_strategy_and_the_share_and_the_cap_survive_a_restart()
    {
        AppliedConfigurationFile file = File();
        CoreConfiguration saved = Sample() with
        {
            RetentionStrategy = Bullseye.Media.Retention.RetentionStrategy.Space,
            CameraSharing = Bullseye.Media.Retention.CameraSharing.EqualSpace,
            GlobalRetention = CoreConfiguration.DefaultRetention with { HighQualityShare = 60, MaxDays = 90, QualitySplit = Bullseye.Media.Retention.QualitySplit.Space },
        };

        file.Save(saved);
        CoreConfiguration loaded = file.Load(out bool unreadable)!;

        Assert.False(unreadable);
        Assert.Equal(Bullseye.Media.Retention.RetentionStrategy.Space, loaded.RetentionStrategy);
        Assert.Equal((60, 90), (loaded.GlobalRetention.HighQualityShare, loaded.GlobalRetention.MaxDays));
        Assert.Equal((Bullseye.Media.Retention.CameraSharing.EqualSpace, Bullseye.Media.Retention.QualitySplit.Space), (loaded.CameraSharing, loaded.GlobalRetention.QualitySplit));
    }

    [Fact]
    public void The_audio_retention_survives_a_restart_and_an_older_file_has_none()
    {
        AppliedConfigurationFile file = File();
        file.Save(Sample() with { GlobalRetention = CoreConfiguration.DefaultRetention with { AudioRetentionDays = 7 } });

        Assert.Equal(7, file.Load(out _)!.GlobalRetention.AudioRetentionDays);

        file.Save(Sample());
        Assert.Null(file.Load(out _)!.GlobalRetention.AudioRetentionDays);
    }

    [Fact]
    public void The_hold_window_of_events_only_survives_a_restart_and_an_older_file_records_always()
    {
        AppliedConfigurationFile file = File();
        DateTimeOffset since = new(2026, 11, 9, 8, 0, 0, 123, TimeSpan.Zero);
        file.Save(Sample() with { GlobalRetention = CoreConfiguration.DefaultRetention with { EventsOnlyHold = TimeSpan.FromMinutes(10), EventsOnlySince = since } });

        // When the camera became Events only survives a restart: footage recorded before it keeps its retention.
        CameraRetention loaded = file.Load(out _)!.GlobalRetention;
        Assert.Equal((TimeSpan.FromMinutes(10), since), (loaded.EventsOnlyHold, loaded.EventsOnlySince));

        file.Save(Sample());
        Assert.Null(file.Load(out _)!.GlobalRetention.EventsOnlyHold);
        Assert.Null(file.Load(out _)!.GlobalRetention.EventsOnlySince);
    }

    [Fact]
    public void The_event_footage_mode_survives_a_restart()
    {
        CameraRetention share = CoreConfiguration.DefaultRetention with
        {
            EventMode = EventFootageMode.Share,
            EventHighQualityDays = 45,
            EventLowQualityDays = 12,
            EventSpacePercent = 35,
            EventQuality = EventFootageQuality.Low,
            EventQualityOwn = true,
            EventHighQualityShare = 70,
        };
        File().Save(Sample() with { GlobalRetention = share });

        Assert.Equal(share, File().Load(out _)!.GlobalRetention);
    }

    /// <summary>A file of the format before the event footage mode: its event days, and the alert days and share that are no longer settings.</summary>
    private void SaveOldFormat(string eventDays)
    {
        File().Save(Sample());
        var box = new SecretBox(Key, SecretPurposes.AppliedConfiguration);
        string json = Encoding.UTF8.GetString(box.Open(System.IO.File.ReadAllBytes(FilePath), []));
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\"Event(Mode|HqDays|LqDays|SpacePercent|Quality|QualityOwn|HqShare)\":[^,}\\]]*", string.Empty);
        old = old.Replace("\"EventDays\":null", $"\"EventDays\":{eventDays},\"AlertHqDays\":7,\"EventShare\":30", StringComparison.Ordinal);
        Assert.DoesNotContain("EventMode", old, StringComparison.Ordinal);
        Assert.Contains("AlertHqDays", old, StringComparison.Ordinal);
        System.IO.File.WriteAllBytes(FilePath, box.Seal(Encoding.UTF8.GetBytes(old), []));
    }

    [Fact]
    public void A_file_saved_with_event_days_before_the_mode_loads_as_the_days_mode_with_both_streams_at_those_days()
    {
        SaveOldFormat("90");

        CoreConfiguration older = File().Load(out bool unreadable)!;

        Assert.False(unreadable);
        CameraRetention global = older.GlobalRetention;
        Assert.Equal((EventFootageMode.Days, 90d, 90d), (global.EventMode, global.EventHighQualityDays, global.EventLowQualityDays));
        Assert.Equal((EventFootageQuality.Split, 20), (global.EventQuality, global.EventSpacePercent));
    }

    [Fact]
    public void A_file_saved_without_event_days_before_the_mode_loads_with_event_footage_off()
    {
        SaveOldFormat("null");

        CoreConfiguration older = File().Load(out bool unreadable)!;

        Assert.False(unreadable);
        Assert.Equal(EventFootageMode.Off, older.GlobalRetention.EventMode);
        Assert.All(older.Cameras, camera => Assert.Equal(EventFootageMode.Off, camera.Retention.EventMode));
    }

    [Fact]
    public void A_file_saved_without_a_split_loads_as_a_split_by_space_for_every_camera()
    {
        // Saved by a build that had a strategy but no split: the wire rule for an absent split is space.
        var box = new SecretBox(Key, SecretPurposes.AppliedConfiguration);
        File().Save(Sample() with { GlobalRetention = CoreConfiguration.DefaultRetention with { QualitySplit = Bullseye.Media.Retention.QualitySplit.Time } });
        string json = Encoding.UTF8.GetString(box.Open(System.IO.File.ReadAllBytes(FilePath), []));
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\"(QualitySplit|Sharing)\":[^,}\\]]*", string.Empty);
        Assert.DoesNotContain("QualitySplit", old, StringComparison.Ordinal);
        System.IO.File.WriteAllBytes(FilePath, box.Seal(Encoding.UTF8.GetBytes(old), []));

        CoreConfiguration? loaded = File().Load(out bool unreadable);

        Assert.False(unreadable);
        Assert.NotNull(loaded);
        Assert.Equal(Bullseye.Media.Retention.QualitySplit.Space, loaded.GlobalRetention.QualitySplit);
        Assert.Equal(Bullseye.Media.Retention.QualitySplit.Space, loaded.Cameras[0].Retention.QualitySplit);
        Assert.Equal(Bullseye.Media.Retention.CameraSharing.EqualTime, loaded.CameraSharing);
    }

    [Fact]
    public void A_file_saved_before_the_strategy_existed_still_loads_and_deletes_by_days()
    {
        // Saved by the release that had no strategy: none of its three new members is in the text. Not loading it
        // would leave the box recording nothing until the control plane speaks, so it must load.
        var box = new SecretBox(Key, SecretPurposes.AppliedConfiguration);
        File().Save(Sample() with { RetentionStrategy = Bullseye.Media.Retention.RetentionStrategy.Space });
        string json = Encoding.UTF8.GetString(box.Open(System.IO.File.ReadAllBytes(FilePath), []));
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\"(Strategy|HighQualityShare|MaxDays)\":[^,}\\]]*", string.Empty);
        Assert.DoesNotContain("HighQualityShare", old, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Strategy\"", old, StringComparison.Ordinal);
        System.IO.File.WriteAllBytes(FilePath, box.Seal(Encoding.UTF8.GetBytes(old), []));

        CoreConfiguration? loaded = File().Load(out bool unreadable);

        Assert.False(unreadable);
        Assert.NotNull(loaded);
        Assert.Equal(Bullseye.Media.Retention.RetentionStrategy.Days, loaded.RetentionStrategy);
        Assert.Equal(30, loaded.Cameras[0].Retention.HighQualityShare);
        Assert.Null(loaded.Cameras[0].Retention.MaxDays);
    }

    [Fact]
    public void A_file_of_another_format_loads_nothing()
    {
        // What a newer release would write: the same content under another format number.
        var box = new SecretBox(Key, SecretPurposes.AppliedConfiguration);
        File().Save(Sample());
        string json = Encoding.UTF8.GetString(box.Open(System.IO.File.ReadAllBytes(FilePath), []));
        Assert.Contains("\"Format\":1,", json, StringComparison.Ordinal);
        System.IO.File.WriteAllBytes(FilePath, box.Seal(Encoding.UTF8.GetBytes(json.Replace("\"Format\":1,", "\"Format\":2,", StringComparison.Ordinal)), []));

        Assert.Null(File().Load(out bool unreadable));
        Assert.True(unreadable);
    }

    [Fact]
    public void The_data_directory_and_the_file_are_the_owners_alone()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File().Save(Sample());

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, System.IO.File.GetUnixFileMode(Path.GetDirectoryName(FilePath)!));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(FilePath));
    }

    [Fact]
    public void No_file_loads_nothing_and_is_not_called_unreadable()
    {
        Assert.Null(File().Load(out bool unreadable));
        Assert.False(unreadable);
    }

    [Fact]
    public void Another_key_another_purpose_a_damaged_file_and_a_cut_one_load_nothing_say_so_and_never_throw()
    {
        File().Save(Sample());
        byte[] whole = System.IO.File.ReadAllBytes(FilePath);

        Assert.Null(File(key: new byte[32]).Load(out bool otherKey));
        Assert.Null(File(purpose: SecretPurposes.CameraCredential).Load(out bool otherPurpose));
        System.IO.File.WriteAllBytes(FilePath, whole[..(whole.Length / 2)]);
        Assert.Null(File().Load(out bool cut));
        whole[^5] ^= 0x40;
        System.IO.File.WriteAllBytes(FilePath, whole);
        Assert.Null(File().Load(out bool flipped));
        System.IO.File.WriteAllBytes(FilePath, [1, 2, 3]);
        Assert.Null(File().Load(out bool tiny));

        Assert.Equal([true, true, true, true, true], [otherKey, otherPurpose, cut, flipped, tiny]);
    }

    [Fact]
    public void A_file_that_opens_and_holds_a_configuration_the_core_would_refuse_whole_loads_nothing()
    {
        // Sealed by this key, so only a bug could have written it: the core must still start, not throw on every start.
        File().Save(Sample() with { SegmentLength = TimeSpan.Zero });

        Assert.Null(File().Load(out bool unreadable));
        Assert.True(unreadable);
    }

    [Fact]
    public void Saving_replaces_the_file_whole_and_leaves_nothing_beside_it()
    {
        AppliedConfigurationFile file = File();
        file.Save(Sample());

        file.Save(Sample() with { Version = 13 });

        Assert.Equal(13, file.Load()!.Version);
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
    }

    [Fact]
    public void A_save_cut_short_before_its_move_leaves_the_old_file_to_load()
    {
        AppliedConfigurationFile file = File();
        file.Save(Sample());

        // What a kill between the write and the move leaves: a half-written new file beside the old one.
        System.IO.File.WriteAllBytes(FilePath + ".new", [9, 9, 9]);

        Assert.Equal(12, file.Load()!.Version);
        file.Save(Sample() with { Version = 14 });
        Assert.Equal(14, file.Load()!.Version);
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
    }

    private static CameraRetention Capped => CoreConfiguration.DefaultRetention with
    {
        RegularHighQualityCap = TimeSpan.FromHours(12),
        RegularLowQualityCap = TimeSpan.FromHours(48),
        EventHighQualityCap = TimeSpan.FromHours(168),
        EventLowQualityCap = TimeSpan.FromHours(87_600),
    };

    [Fact]
    public void The_caps_survive_a_save_and_a_load()
    {
        File().Save(Sample() with { GlobalRetention = Capped });

        CameraRetention loaded = File().Load(out _)!.GlobalRetention;

        Assert.Equal(Capped, loaded);
    }

    [Fact]
    public void A_file_saved_before_the_caps_loads_with_no_cap()
    {
        // Saved by a build before the caps: the same file without the four members.
        var box = new SecretBox(Key, SecretPurposes.AppliedConfiguration);
        File().Save(Sample() with { GlobalRetention = Capped });
        string json = Encoding.UTF8.GetString(box.Open(System.IO.File.ReadAllBytes(FilePath), []));
        Assert.Contains("CapRegularHqTicks", json, StringComparison.Ordinal);
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\"Cap(Regular|Event)(Hq|Lq)Ticks\":[^,}\\]]*", string.Empty);
        Assert.DoesNotMatch("Cap(Regular|Event)", old);
        System.IO.File.WriteAllBytes(FilePath, box.Seal(Encoding.UTF8.GetBytes(old), []));

        CoreConfiguration? loaded = File().Load(out bool unreadable);

        Assert.False(unreadable);
        Assert.NotNull(loaded);
        foreach (CameraRetention retention in loaded.Cameras.Select(camera => camera.Retention).Append(loaded.GlobalRetention))
        {
            Assert.Equal<TimeSpan?[]>([null, null, null, null], [retention.RegularHighQualityCap, retention.RegularLowQualityCap, retention.EventHighQualityCap, retention.EventLowQualityCap]);
        }
    }
}
