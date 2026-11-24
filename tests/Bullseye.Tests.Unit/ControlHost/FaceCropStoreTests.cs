using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 6 (D7, PR 183's review): the faces' crop files. A sighting's crop is under the faces module's capped folder; a gallery
/// sample's crop is its own copy, under a folder no cap reaches, so the cap that keeps track crops at 1 GiB never takes a person's
/// gallery. Placeholder bytes only.
/// </summary>
public sealed class FaceCropStoreTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_gallery_copy_is_its_own_file_and_the_track_crops_cap_never_takes_it()
    {
        // A cap of one byte: every older track crop is over it.
        var crops = new EnrichmentCropStore(_directory.Path, NullLoggerFactory.Instance, new Dictionary<string, long> { ["faces"] = 1 });
        var faces = new FaceCropStore(crops, "faces");
        string sighting = faces.WriteSighting("gate", Day, "0193a0000000aaaaaaaaaaaaaaaaaaaa", [0xFF, 0xD8, 1]);

        string? sample = faces.CopyToGallery(sighting, "0193a0000000bbbbbbbbbbbbbbbbbbbb", "0193a0000000cccccccccccccccccccc", Day);

        Assert.NotNull(sample);
        Assert.NotEqual(sighting, sample);
        Assert.StartsWith(faces.GalleryFolder + "/", sample, StringComparison.Ordinal);
        Assert.Null(crops.CapOf(faces.GalleryFolder));
        Assert.Equal([0xFF, 0xD8, 1], File.ReadAllBytes(crops.PathOf(sample!)!));

        // Every file old enough for the cap to take it: the track crops go, the gallery copy stays.
        string[] older = [.. Enumerable.Range(0, 3).Select(n => faces.WriteSighting("gate", Day, $"0193a0000001aaaaaaaaaaaaaaaaaaa{n}", [0xFF, 0xD8, 2]))];
        foreach (string reference in older.Append(sighting).Append(sample!))
        {
            File.SetLastWriteTimeUtc(crops.PathOf(reference)!, DateTime.UtcNow.AddHours(-1));
        }

        crops.KeepUnderCap();

        Assert.All(older.Append(sighting), reference => Assert.Null(crops.PathOf(reference)));
        Assert.NotNull(crops.PathOf(sample!));
    }

    [Fact]
    public void A_gone_sighting_crop_copies_nothing()
    {
        var crops = new EnrichmentCropStore(_directory.Path, NullLoggerFactory.Instance);
        var faces = new FaceCropStore(crops, "faces");

        Assert.Null(faces.CopyToGallery("faces/gate/2026-11-24/0193a0000000aaaaaaaaaaaaaaaaaaaa.jpg", "0193a0000000bbbbbbbbbbbbbbbbbbbb",
            "0193a0000000cccccccccccccccccccc", Day));
    }
}
