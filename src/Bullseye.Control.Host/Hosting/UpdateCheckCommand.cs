using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// <c>--update-check</c>: the update gate the updater runs inside the container with <c>docker exec</c> (spec D2-c). It reads the
/// running control plane over the loopback, a <c>release.json</c> and a snapshot it is handed, and the sizes on the data volume; it
/// writes nothing but one JSON line to standard output.
/// <list type="bullet">
/// <item><c>preflight &lt;release.json&gt;</c>, before anything stops: 0 when the update may run, 3 to 8 for each refusal
/// (<see cref="PreflightRefusal"/>), the lowest when several hold.</item>
/// <item><c>snapshot</c>: the version and the cameras recording now, for <c>verify</c> after the switch.</item>
/// <item><c>verify &lt;version&gt; [&lt;snapshot file&gt;]</c>, after the switch: 0 when <see cref="UpdateGate"/> passes, 1 otherwise.</item>
/// </list>
/// Every mode exits 1 when the control plane does not answer, and 2 on a usage error (a missing or unreadable file included).
/// </summary>
public static class UpdateCheckCommand
{
    /// <summary>The compose contract the compose file gives the container (spec D6).</summary>
    public const string ComposeContractVariable = "BULLSEYE_COMPOSE_CONTRACT";

    private const int Failed = 1;
    private const int Usage = 2;

    // One line for a script to read, not HTML: a version's + and a message's quotes stay as they are.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args, Func<string, string?> environment, string dataDirectory, IUpdateFactsSource facts, IDataSpace space, TextWriter output, TextWriter errors)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errors);
        return args switch
        {
            ["snapshot"] => await SnapshotAsync(facts, output, errors).ConfigureAwait(false),
            ["verify", string version] => await VerifyAsync(version, null, facts, output, errors).ConfigureAwait(false),
            ["verify", string version, string snapshot] => await VerifyAsync(version, snapshot, facts, output, errors).ConfigureAwait(false),
            ["preflight", string release] => await PreflightAsync(release, environment, dataDirectory, facts, space, output, errors).ConfigureAwait(false),
            _ => await UsageAsync(errors, "usage: --update-check preflight <release.json> | snapshot | verify <version> [<snapshot file>]").ConfigureAwait(false),
        };
    }

    private static async Task<int> SnapshotAsync(IUpdateFactsSource source, TextWriter output, TextWriter errors)
    {
        if (await source.ReadAsync(CancellationToken.None).ConfigureAwait(false) is not { } now)
        {
            return await NoAnswerAsync(errors).ConfigureAwait(false);
        }

        await output.WriteLineAsync(JsonSerializer.Serialize(new Snapshot(now.Version, [.. now.Recording.Distinct().Order(StringComparer.Ordinal)]), Json)).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> VerifyAsync(string version, string? snapshotFile, IUpdateFactsSource source, TextWriter output, TextWriter errors)
    {
        if (!ProductVersion.TryParse(version, out _))
        {
            return await UsageAsync(errors, $"'{version}' is not a version, X.Y.Z[-prerelease][+commit]").ConfigureAwait(false);
        }

        HashSet<string> before = new(StringComparer.Ordinal);
        if (snapshotFile is not null)
        {
            try
            {
                Snapshot? snapshot = JsonSerializer.Deserialize<Snapshot>(await File.ReadAllTextAsync(snapshotFile).ConfigureAwait(false), Json);
                before.UnionWith(snapshot?.Recording ?? throw new JsonException("no \"recording\" list"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return await UsageAsync(errors, $"The snapshot {snapshotFile} cannot be read: {error.Message}").ConfigureAwait(false);
            }
        }

        GateFacts now = (await source.ReadAsync(CancellationToken.None).ConfigureAwait(false))?.ToGate() ?? GateFacts.Unanswered;
        GateResult result = UpdateGate.Evaluate(version, before, now);
        await output.WriteLineAsync(JsonSerializer.Serialize(new Verdict(result.Pass, result.Failed), Json)).ConfigureAwait(false);
        return result.Pass ? 0 : Failed;
    }

    private static async Task<int> PreflightAsync(
        string releaseFile, Func<string, string?> environment, string dataDirectory, IUpdateFactsSource source, IDataSpace space, TextWriter output, TextWriter errors)
    {
        ReleaseManifest target;
        try
        {
            target = ReleaseManifest.Parse(await File.ReadAllTextAsync(releaseFile).ConfigureAwait(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            return await UsageAsync(errors, $"{releaseFile} cannot be read: {error.Message}").ConfigureAwait(false);
        }

        if (await source.ReadAsync(CancellationToken.None).ConfigureAwait(false) is not { } now)
        {
            return await NoAnswerAsync(errors).ConfigureAwait(false);
        }

        int? compose = int.TryParse(environment(ComposeContractVariable), NumberStyles.None, CultureInfo.InvariantCulture, out int contract) ? contract : null;
        var running = new PreflightFacts(
            now.Version, now.ControlSchema, compose, now.Ai is { } ai ? new ExternalAiFacts(ai.Address, ai.Contract) : null, space.BackupBytes(dataDirectory), space.FreeBytes(dataDirectory));
        PreflightResult result = UpdatePreflight.Evaluate(target, running);
        await output.WriteLineAsync(JsonSerializer.Serialize(
            new Preflight(result.Pass, [.. result.Refused.Select(refusal => new PreflightLine(refusal.Name, (int)refusal.Reason, refusal.Message))]), Json)).ConfigureAwait(false);
        foreach (Refusal refusal in result.Refused)
        {
            await errors.WriteLineAsync(refusal.Message).ConfigureAwait(false);
        }

        return result.ExitCode;
    }

    private static async Task<int> NoAnswerAsync(TextWriter errors)
    {
        await errors.WriteLineAsync("The control plane does not answer on the loopback, or did not write its update token.").ConfigureAwait(false);
        return Failed;
    }

    private static async Task<int> UsageAsync(TextWriter errors, string message)
    {
        await errors.WriteLineAsync(message).ConfigureAwait(false);
        return Usage;
    }

    private sealed record Snapshot(
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("recording")] IReadOnlyList<string>? Recording);

    private sealed record Verdict(
        [property: JsonPropertyName("pass")] bool Pass,
        [property: JsonPropertyName("failed")] IReadOnlyList<string> Failed);

    private sealed record Preflight(
        [property: JsonPropertyName("pass")] bool Pass,
        [property: JsonPropertyName("refused")] IReadOnlyList<PreflightLine> Refused);

    private sealed record PreflightLine(
        [property: JsonPropertyName("reason")] string Reason,
        [property: JsonPropertyName("exit")] int Exit,
        [property: JsonPropertyName("message")] string Message);
}
