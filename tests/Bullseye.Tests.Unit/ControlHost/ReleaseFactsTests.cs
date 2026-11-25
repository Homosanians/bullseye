using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Contracts.Media;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

// What each host's --release-facts prints, the numbers deploy/release/make-release-json.sh copies into release.json: the
// updater and the version check compare them between releases, so they must say what this build really is.
public sealed class ReleaseFactsTests
{
    [Fact]
    public void ControlSchemaEqualsMigrationCount()
    {
        using JsonDocument facts = JsonDocument.Parse(ReleaseFacts.Json());

        int control = facts.RootElement.GetProperty("control").GetInt32();
        Assert.Equal(ControlDatabase.Migrations.Count, control);
        Assert.Equal(ControlDatabase.SchemaVersion, control);
    }

    // Bump on a wire change: each literal is the revision a peer relies on. A change to media_core.proto or ai_host.proto that
    // the other side must know about raises its revision, and this test with it; the API's version changes with its route group.
    [Fact]
    public void ContractsArePinned()
    {
        Assert.Equal("v1", Access.ApiVersion);
        Assert.Equal(4, ContractRevision.Current);
        Assert.Equal(1, AiContractRevision.Current);

        using JsonDocument facts = JsonDocument.Parse(ReleaseFacts.Json());
        JsonElement contracts = facts.RootElement.GetProperty("contracts");
        Assert.Equal("v1", contracts.GetProperty("api").GetString());
        Assert.Equal(4, contracts.GetProperty("mediaControl").GetInt32());
        Assert.Equal(1, contracts.GetProperty("aiHost").GetInt32());
    }

    // The exact text the release script reads: one line, compact, the keys in this order and no others.
    [Fact]
    public void ControlFactsAreOneCompactLine()
    {
        Assert.Equal(
            $$$"""{"control":{{{ControlDatabase.SchemaVersion}}},"contracts":{"api":"v1","mediaControl":4,"aiHost":1}}""",
            ReleaseFacts.Json());
    }

    [Fact]
    public void MediaFactsSayTheIndexSchema()
    {
        Assert.Equal(2, SegmentIndexSchema.Version);
        Assert.Equal($$$"""{"index":{{{SegmentIndexSchema.Version}}}}""", MediaReleaseFacts.Json());
    }
}
