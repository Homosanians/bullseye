using System.Text.Json;
using System.Text.Json.Serialization;
using Bullseye.Contracts.Ai;
using Bullseye.Contracts.Media;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// What this build of the control host is, for the release manifest: its database schema and the contracts it speaks. Printed by
/// <c>--release-facts</c> as one compact JSON line, <c>{"control":N,"contracts":{"api":"v1","mediaControl":N,"aiHost":N}}</c>;
/// the release job runs it in the built image and <c>deploy/release/make-release-json.sh</c> copies the numbers into
/// <c>release.json</c> (spec D2-d). The script accepts only this shape, so a new key here needs the script changed too.
/// </summary>
public static class ReleaseFacts
{
    /// <summary>The facts as one line of JSON.</summary>
    public static string Json() => JsonSerializer.Serialize(
        new ControlFacts(ControlDatabase.Migrations.Count, new ContractFacts(Access.ApiVersion, ContractRevision.Current, AiContractRevision.Current)));

    private sealed record ControlFacts(
        [property: JsonPropertyName("control")] int Control,
        [property: JsonPropertyName("contracts")] ContractFacts Contracts);

    private sealed record ContractFacts(
        [property: JsonPropertyName("api")] string Api,
        [property: JsonPropertyName("mediaControl")] int MediaControl,
        [property: JsonPropertyName("aiHost")] int AiHost);
}
