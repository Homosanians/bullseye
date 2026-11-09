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
    public void The_crop_folder_is_capped_oldest_day_first()
    {
        EnrichmentCropStore crops = Store(platesCap: 250);
        string oldest = crops.Write("plates", "gate", Day.AddDays(-2), "a", Bytes(100));
        string older = crops.Write("plates", "yard", Day.AddDays(-1), "b", Bytes(100));
        string faces = crops.Write("faces", "gallery", Day.AddDays(-9), "f", Bytes(500));

        string newest = crops.Write("plates", "gate", Day, "c", Bytes(100));

        Assert.Null(crops.PathOf(oldest));
        Assert.NotNull(crops.PathOf(older));
        Assert.NotNull(crops.PathOf(newest));

        // A module without a cap is never thinned.
        Assert.NotNull(crops.PathOf(faces));

        // The newest day alone over the cap: its oldest files go, never the one just written.
        string last = crops.Write("plates", "gate", Day, "d", Bytes(200));
        Assert.Null(crops.PathOf(older));
        Assert.Null(crops.PathOf(newest));
        Assert.NotNull(crops.PathOf(last));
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
