using System.Text.Json;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SiteIdTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private string DatabasePath => Path.Combine(_directory.Path, ControlDatabase.FileName);

    private static string? Stored(ControlDatabase database)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM system_identity WHERE key = 'site_id';";
        return command.ExecuteScalar() as string;
    }

    [Fact]
    public void The_site_id_is_made_once_and_never_changes()
    {
        string first;
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            first = database.SiteId();

            // Written at the first start, already there before anyone asks.
            Assert.Equal(first, Stored(database));
            Assert.Equal(first, database.SiteId());
        }

        using ControlDatabase reopened = ControlDatabase.Open(DatabasePath);
        Assert.Equal(first, reopened.SiteId());
        Assert.Equal(first, Stored(reopened));
    }

    [Fact]
    public void A_site_id_is_sixteen_random_bytes_in_hex_and_another_box_has_another()
    {
        using var other = new TempDirectory();
        using ControlDatabase ours = ControlDatabase.Open(DatabasePath);
        using ControlDatabase theirs = ControlDatabase.Open(Path.Combine(other.Path, ControlDatabase.FileName));

        Assert.Matches("^[0-9a-f]{32}$", ours.SiteId());
        Assert.NotEqual(ours.SiteId(), theirs.SiteId());
    }

    [Fact]
    public void A_database_from_before_the_site_id_gets_one_when_it_is_migrated()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(5)]))
        {
            Assert.Equal("5", ReadSchemaVersion(old));
        }

        using ControlDatabase migrated = ControlDatabase.Open(DatabasePath);

        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), ReadSchemaVersion(migrated));
        Assert.Matches("^[0-9a-f]{32}$", migrated.SiteId());
    }

    [Fact]
    public async Task An_admin_is_told_the_site_id_in_the_health_answer()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        string expected = host.Services.GetRequiredService<ControlDatabase>().SiteId();

        JsonElement health = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/health")).RootElement;

        Assert.Equal(expected, health.GetProperty("siteId").GetString());
    }

    private static string? ReadSchemaVersion(ControlDatabase database)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
        return command.ExecuteScalar()?.ToString();
    }
}
