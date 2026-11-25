namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// What the running control plane says about itself for the update gate, as <c>GET health/update</c> gives it: its version, whether
/// it answers at all, whether the media core answers and runs the database's configuration version, and the cameras whose main
/// stream is receiving.
/// </summary>
public sealed record GateFacts(string Version, bool ControlAnswers, bool MediaCoreAnswers, bool ConfigApplied, IReadOnlySet<string> Recording)
{
    /// <summary>A control plane that did not answer: nothing holds.</summary>
    public static GateFacts Unanswered { get; } = new(string.Empty, false, false, false, new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>The gate's verdict, and what failed: <c>version</c>, <c>control</c>, <c>media-core</c>, <c>config</c>, <c>camera:&lt;id&gt;</c>.</summary>
public sealed record GateResult(bool Pass, IReadOnlyList<string> Failed);

/// <summary>
/// The update gate after a switch (spec D2-c): the updater counts an update done only when this passes, and rolls back otherwise.
/// Docker's health is not enough: the image's health check lets the media core be away (a restart would stop the recording), so a
/// release whose recorder never comes up would look healthy. A pure decision over what the running process reported.
/// </summary>
public static class UpdateGate
{
    /// <summary>
    /// How long <c>health/update</c> waits for a separate AI host's contract. Well inside the probe's own <see cref="HealthProbe.Timeout"/>,
    /// so a host that takes the connection and never answers comes back as one that does not answer (a refusal, 6), not as a control
    /// plane that does not (1).
    /// </summary>
    public static readonly TimeSpan AiProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Passes when the running version is <paramref name="expectedVersion"/> (the commit is ignored), the control plane and the media core
    /// answer, the media core applied the database's configuration, and every camera in <paramref name="before"/> records again. A
    /// camera not recording before the update is not the update's doing and does not count; one added since is ignored.
    /// </summary>
    public static GateResult Evaluate(string expectedVersion, IReadOnlySet<string> before, GateFacts now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        List<string> failed = [];
        if (!(ProductVersion.TryParse(expectedVersion, out ProductVersion expected)
            && ProductVersion.TryParse(now.Version, out ProductVersion running)
            && expected.CompareTo(running) == 0))
        {
            failed.Add("version");
        }

        if (!now.ControlAnswers)
        {
            failed.Add("control");
        }

        if (!now.MediaCoreAnswers)
        {
            failed.Add("media-core");
        }

        if (!now.ConfigApplied)
        {
            failed.Add("config");
        }

        failed.AddRange(before.Where(id => !now.Recording.Contains(id)).Order(StringComparer.Ordinal).Select(id => "camera:" + id));
        return new GateResult(failed.Count == 0, failed);
    }
}
