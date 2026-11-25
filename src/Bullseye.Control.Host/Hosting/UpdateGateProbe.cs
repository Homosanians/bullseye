using System.Net.Http.Json;
using System.Text.Json;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The answer of <c>GET health/update</c>: the running version, the schema the control database is at, whether the media core answers
/// (<c>answers</c> or <c>away</c>) and runs the database's configuration version, the cameras whose main stream is receiving, and a
/// separate AI host when one is set (<c>BULLSEYE_AI_ADDRESS</c>); null for the AI host in the image, which is updated with it.
/// </summary>
public sealed record UpdateFacts(string Version, int ControlSchema, string MediaCore, bool ConfigApplied, IReadOnlyList<string> Recording, UpdateAiFacts? Ai = null)
{
    /// <summary>The same facts as the gate weighs them.</summary>
    public GateFacts ToGate() => new(Version, true, MediaCore == "answers", ConfigApplied, new HashSet<string>(Recording, StringComparer.Ordinal));
}

/// <summary>A separate AI host: its address, and the contract revision it reported (null when it did not answer).</summary>
public sealed record UpdateAiFacts(string Address, int? Contract);

/// <summary>Where the update gate gets the running control plane's facts: the probe, or a fake in tests.</summary>
public interface IUpdateFactsSource
{
    /// <summary>The facts, or null when the control plane did not answer.</summary>
    Task<UpdateFacts?> ReadAsync(CancellationToken cancellation);
}

/// <summary>
/// Reads <c>GET health/update</c> from the running control plane over the loopback, as <see cref="HealthProbe"/> reads
/// <c>health/ready</c>, sending the token the control plane wrote at its start. It only reads: no database, key or file but the token.
/// </summary>
public sealed class UpdateGateProbe(ControlOptions options) : IUpdateFactsSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<UpdateFacts?> ReadAsync(CancellationToken cancellation)
    {
        if (UpdateToken.ReadFrom(options.DataDirectory) is not { } token)
        {
            return null;
        }

        using HttpClient http = HealthProbe.NewClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, HealthProbe.AddressFor(options, "health/update"));
        request.Headers.Add(UpdateToken.Header, token);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            return response.StatusCode == System.Net.HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<UpdateFacts>(Json, cancellation).ConfigureAwait(false)
                : null;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
