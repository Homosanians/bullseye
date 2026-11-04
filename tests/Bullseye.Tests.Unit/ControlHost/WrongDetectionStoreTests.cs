using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The wrong-detection dataset (D29, Q18): what "False alarm" keeps, and what it outlives.</summary>
public sealed class WrongDetectionStoreTests : IDisposable
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly LogsHarness _harness = new();
    private readonly ObjectStore _objects;
    private readonly BestFrameStore _frames;

    public WrongDetectionStoreTests()
    {
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _frames = new BestFrameStore(_harness.Directory.Path, _harness.Loggers);
    }

    public void Dispose() => _harness.Dispose();

    private WrongDetectionStore Store(long maxBytes = WrongDetectionStore.MaxBytes) => new(_harness.Database, _frames, _harness.Time, maxBytes);

    /// <summary>An ended event with one object of <paramref name="source"/> in review item <paramref name="item"/>, and its best frame.</summary>
    private (BoxEvent Event, string ObjectId) Seen(string item, string source = "server_analytics", DateTimeOffset? at = null, int frameBytes = 100)
    {
        DateTimeOffset start = at ?? LogsHarness.Start;
        var e = new BoxEvent(EventIds.New(start, Random), source, "person", "gate", EventSeverity.Info, start, start.AddSeconds(20), "Detector: person", new Dictionary<string, string>());
        _harness.Events.Insert(e);
        string id = GlobalIds.New(start, Random);
        string reference = _frames.Write("gate", id, start, new byte[frameBytes]);
        LogsHarness.PutObject(_harness.Database, _objects, new ObjectRow(id, "gate", source, "person", null, start, start.AddSeconds(20), "event", 0.91, "t1", e.Id, item, start,
            BoxPath: [1, 2, 3], BestFrameAt: start.AddSeconds(3), BestFrameRef: reference, Model: "yolo", ModelVersion: "11n"));
        _objects.Upsert(new ReviewItemRow(item, "gate", start, start.AddSeconds(20), "alert"));
        return (e, id);
    }

    [Fact]
    public void A_mark_records_each_object_of_our_source_with_its_model_and_version_and_copies_its_best_frame()
    {
        (_, string ours) = Seen("i1");
        Seen("i1", source: "onvif_profile_m");
        WrongDetectionStore store = Store();

        Assert.True(store.Mark("i1", "ann", "a1"));

        Dictionary<string, string> rows = _harness.Rows("wrong_detections");
        string row = Assert.Single(rows.Values);
        string[] columns = row.Split('|', 7);
        Assert.Equal(("i1", "a1", "ann"), (columns[1], columns[2], columns[3]));
        using JsonDocument objects = JsonDocument.Parse(columns[6]);
        JsonElement kept = Assert.Single(objects.RootElement.EnumerateArray());
        Assert.Equal((ours, "person", "yolo", "11n"), (kept.GetProperty("id").GetString(), kept.GetProperty("label").GetString(),
            kept.GetProperty("model").GetString(), kept.GetProperty("model_version").GetString()));
        Assert.Single(Directory.GetFiles(store.Folder, ours + ".jpg", SearchOption.AllDirectories));
        Assert.Equal((1, 100L), store.Size());
        Assert.Equal(["i1"], store.MarkedOf("ann", ["i1", "i2"]));
        Assert.Empty(store.MarkedOf("bob", ["i1"]));
    }

    [Fact]
    public void Unmarking_deletes_that_mark_and_its_copies()
    {
        Seen("i1");
        WrongDetectionStore store = Store();
        store.Mark("i1", "ann");

        Assert.True(store.Unmark("i1", "ann"));

        Assert.Equal((0, 0L), store.Size());
        Assert.False(store.Unmark("i1", "ann"));
    }

    [Fact]
    public void The_dataset_survives_the_purge_of_its_review_item_and_footage()
    {
        Seen("i1", at: LogsHarness.Start.AddDays(-10));
        WrongDetectionStore store = Store();
        store.Mark("i1", "ann");

        Assert.Equal(1, _harness.Events.Purge(LogsHarness.Start.AddDays(-1), keepAtMost: 1000));
        _frames.DeleteDaysBefore("gate", LogsHarness.Start);

        Assert.Equal((1, 100L), store.Size());
    }

    [Fact]
    public void Past_its_cap_the_oldest_marks_go_first()
    {
        Seen("i1", frameBytes: 600);
        Seen("i2", frameBytes: 600);
        WrongDetectionStore store = Store(maxBytes: 1000);

        store.Mark("i1", "ann");
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        store.Mark("i2", "ann");

        Assert.Equal(["i2"], store.MarkedOf("ann", ["i1", "i2"]));
        Assert.Equal((1, 600L), store.Size());
    }

    [Fact]
    public void Clear_empties_the_dataset()
    {
        Seen("i1");
        WrongDetectionStore store = Store();
        store.Mark("i1", "ann");

        store.Clear();

        Assert.Equal((0, 0L), store.Size());
        Assert.Empty(store.MarkedOf("ann", ["i1"]));
    }

    [Fact]
    public void An_item_with_no_object_of_our_source_records_nothing()
    {
        Seen("i1", source: "onvif_profile_m");

        Assert.False(Store().Mark("i1", "ann"));
        Assert.Equal((0, 0L), Store().Size());
    }
}
