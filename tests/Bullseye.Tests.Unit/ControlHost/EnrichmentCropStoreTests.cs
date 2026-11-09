using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>1f Task 12 (D12): the one owner of the modules' crop files, its cap, its refs and its orphan sweep. Crops are placeholder bytes.</summary>
public sealed class EnrichmentCropStoreTests : IDisposable
{
    private static readonly DateTimeOffset Day = LogsHarness.Start;

    private readonly LogsHarness _logs = new();

    public void Dispose() => _logs.Dispose();

    private EnrichmentCropStore Store(long? platesCap = null) =>
        new(_logs.Directory.Path, _logs.Loggers, platesCap is { } cap ? new Dictionary<string, long>(StringComparer.Ordinal) { ["plates"] = cap } : null);

    private static byte[] Bytes(int count) => [.. Enumerable.Repeat((byte)0xAB, count)];

    /// <summary>Makes a file look written <paramref name="ago"/>.</summary>
    private static void Age(EnrichmentCropStore crops, string crop, TimeSpan ago) =>
        File.SetLastWriteTimeUtc(crops.PathOf(crop)!, DateTime.UtcNow - ago);

    [Fact]
    public void A_crop_is_kept_under_its_module_owner_and_day_with_its_context_beside_it()
    {
        EnrichmentCropStore crops = Store();

        string crop = crops.Write("plates", "gate", Day, "r1", Bytes(3), Bytes(2));

        Assert.Equal("plates/gate/2026-10-24/r1.jpg", crop);
        Assert.Equal(3, new FileInfo(crops.PathOf(crop)!).Length);
        Assert.Equal(2, new FileInfo(crops.PathOf(EnrichmentCropStore.ContextOf(crop))!).Length);

        crops.Delete([crop]);

        Assert.Null(crops.PathOf(crop));
        Assert.Null(crops.PathOf(EnrichmentCropStore.ContextOf(crop)));
    }

    [Fact]
    public void The_crop_folder_is_capped_oldest_written_first()
    {
        EnrichmentCropStore crops = Store(platesCap: 250);
        string oldest = crops.Write("plates", "yard", Day, "a", Bytes(100));
        string older = crops.Write("plates", "gate", Day.AddDays(-2), "b", Bytes(100));
        string faces = crops.Write("faces", "gallery", Day.AddDays(-9), "f", Bytes(500));
        Age(crops, oldest, TimeSpan.FromHours(3));
        Age(crops, older, TimeSpan.FromHours(2));
        Age(crops, faces, TimeSpan.FromHours(9));

        string newest = crops.Write("plates", "gate", Day, "c", Bytes(100));

        // By when it was written, not by the day it is filed under.
        Assert.Null(crops.PathOf(oldest));
        Assert.NotNull(crops.PathOf(older));
        Assert.NotNull(crops.PathOf(newest));

        // A module without a cap is never thinned.
        Assert.NotNull(crops.PathOf(faces));
    }

    [Fact]
    public void The_cap_never_takes_the_crop_being_written_nor_a_fresh_one_even_filed_under_an_old_day()
    {
        EnrichmentCropStore crops = Store(platesCap: 150);
        string fresh = crops.Write("plates", "gate", Day, "fresh", Bytes(100));

        // A re-index writes into the object's old day: the crop it writes, and the one written a moment ago, stay.
        string reindexed = crops.Write("plates", "gate", Day.AddDays(-30), "reindexed", Bytes(100), Bytes(50));

        Assert.NotNull(crops.PathOf(reindexed));
        Assert.NotNull(crops.PathOf(EnrichmentCropStore.ContextOf(reindexed)));
        Assert.NotNull(crops.PathOf(fresh));
    }

    [Fact]
    public void Half_written_files_are_swept_and_never_counted_toward_the_cap()
    {
        using var control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        EnrichmentCropStore crops = Store(platesCap: 150);
        string folder = Path.Combine(crops.Folder, "plates", "gate", "2026-10-24");
        Directory.CreateDirectory(folder);
        string old = Path.Combine(folder, "cut.jpg" + EnrichmentCropStore.PartialSuffix);
        string young = Path.Combine(folder, "writing.jpg" + EnrichmentCropStore.PartialSuffix);
        File.WriteAllBytes(old, Bytes(1000));
        File.WriteAllBytes(young, Bytes(1000));
        File.SetLastWriteTimeUtc(old, _logs.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        File.SetLastWriteTimeUtc(young, _logs.Time.GetUtcNow().UtcDateTime);
        string kept = crops.Write("plates", "gate", Day, "kept", Bytes(100));
        Age(crops, kept, TimeSpan.FromHours(1));
        crops.KeepUnderCap();
        Assert.NotNull(crops.PathOf(kept));

        int swept = new EnrichmentCropSweep(crops, _logs.Database, control, _logs.Time, _logs.Loggers).SweepOnce();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.True(swept >= 1);
    }

    [Fact]
    public void A_ref_through_a_link_is_refused()
    {
        EnrichmentCropStore crops = Store();
        string outside = Path.Combine(_logs.Directory.Path, "elsewhere");
        Directory.CreateDirectory(Path.Combine(outside, "2026-10-24"));
        File.WriteAllBytes(Path.Combine(outside, "2026-10-24", "r1.jpg"), [1]);
        Directory.CreateDirectory(Path.Combine(crops.Folder, "plates"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(crops.Folder, "plates", "gate"), outside);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Making a link needs a right this machine does not give (Windows without developer mode): nothing to check here.
            return;
        }

        Assert.Null(crops.PathOf("plates/gate/2026-10-24/r1.jpg"));
        crops.Delete(["plates/gate/2026-10-24/r1.jpg"]);
        Assert.True(File.Exists(Path.Combine(outside, "2026-10-24", "r1.jpg")));
        Assert.Throws<ArgumentException>(() => crops.Write("plates", "gate", Day, "r2", Bytes(1)));
    }

    [Theory]
    [InlineData("../plates/gate/2026-10-24/r1.jpg")]
    [InlineData("plates/../../secret/2026-10-24/r1.jpg")]
    [InlineData("/etc/2026-10-24/x/r1.jpg")]
    [InlineData("plates/gate/2026-10-24/r1.png")]
    [InlineData("plates/gate/r1.jpg")]
    [InlineData("C:/plates/gate/2026-10-24/r1.jpg")]
    public void A_crop_ref_outside_the_folder_is_refused(string reference)
    {
        EnrichmentCropStore crops = Store();
        string outside = Path.Combine(_logs.Directory.Path, "r1.jpg");
        File.WriteAllBytes(outside, [1]);

        Assert.Null(crops.PathOf(reference));
        crops.Delete([reference]);

        Assert.True(File.Exists(outside));
        Assert.Throws<ArgumentException>(() => crops.Write("../x", "gate", Day, "r1", Bytes(1)));
        Assert.Throws<ArgumentException>(() => crops.Write("plates", "gate", Day, "../r1", Bytes(1)));
    }

    [Fact]
    public void The_sweep_deletes_old_crop_files_no_row_names_and_keeps_young_ones()
    {
        using var control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        EnrichmentCropStore crops = Store();
        string orphan = crops.Write("plates", "gate", Day, "orphan", Bytes(3), Bytes(3));
        string young = crops.Write("plates", "gate", Day, "young", Bytes(3));
        File.SetLastWriteTimeUtc(crops.PathOf(orphan)!, _logs.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        File.SetLastWriteTimeUtc(crops.PathOf(EnrichmentCropStore.ContextOf(orphan))!, _logs.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        File.SetLastWriteTimeUtc(crops.PathOf(young)!, _logs.Time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(1));

        int swept = new EnrichmentCropSweep(crops, _logs.Database, control, _logs.Time, _logs.Loggers).SweepOnce();

        Assert.Equal(1, swept);
        Assert.Null(crops.PathOf(orphan));
        Assert.Null(crops.PathOf(EnrichmentCropStore.ContextOf(orphan)));
        Assert.NotNull(crops.PathOf(young));
    }
}
