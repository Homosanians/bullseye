using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The event types a camera sent that made no event: one row per camera, source and kind, written at most once a minute.</summary>
public sealed class SeenKindStoreTests : IDisposable
{
    private const string TooDark = "vendor.VideoSource/ImageTooDark/ImagingService";

    private readonly LogsHarness _logs = new();

    private SeenKindStore Store() => new(_logs.Database, _logs.Time);

    [Fact]
    public void A_kind_is_kept_per_camera_with_its_case_and_listed_like_the_event_log()
    {
        SeenKindStore store = Store();
        store.Saw("gate", "onvif_profile_t", TooDark);
        store.Saw("yard", "onvif_profile_t", "io_input");

        Assert.Equal(
            [("onvif_profile_t", "io_input", (string?)"yard"), ("onvif_profile_t", TooDark, "gate")],
            store.Kinds());
    }

    [Fact]
    public void A_chatty_camera_is_written_once_a_minute_per_kind_and_the_last_seen_time_moves_on()
    {
        SeenKindStore store = Store();
        for (int i = 0; i < 100; i++)
        {
            store.Saw("gate", "onvif_profile_t", TooDark);
        }

        store.Saw("gate", "onvif_profile_t", "io_input");
        Assert.Equal(2, store.Writes);
        Assert.Equal(_logs.Time.GetUtcNow().ToUnixTimeMilliseconds(), LastSeen());

        _logs.Time.Advance(TimeSpan.FromSeconds(59));
        store.Saw("gate", "onvif_profile_t", TooDark);
        Assert.Equal(2, store.Writes);

        _logs.Time.Advance(TimeSpan.FromSeconds(1));
        store.Saw("gate", "onvif_profile_t", TooDark);
        Assert.Equal(3, store.Writes);
        Assert.Equal(_logs.Time.GetUtcNow().ToUnixTimeMilliseconds(), LastSeen());
        Assert.Equal(2, store.Kinds().Count);
    }

    private long LastSeen()
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT last_seen_ms FROM seen_kinds WHERE camera_id = 'gate' AND kind = $kind;";
        command.Parameters.AddWithValue("$kind", TooDark);
        return (long)command.ExecuteScalar()!;
    }

    public void Dispose() => _logs.Dispose();
}
