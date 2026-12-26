using Bullseye.Control.Host.Hosting;

// The control plane process: the API, the web app, and the link to the media core.
// Everything it is started with comes from environment variables; see ControlOptions.
// Exit codes: 0 = stopped in order, 1 = stopped, not in order (the log says so), 2 = it could not start (the reason is on standard error and in the log),
// a listener that cannot bind included. Where it listens: ListenSetup (HTTPS on 8443 and a redirect on 8080 by default).
// Started with --health it is the container's health check instead (HealthProbe): 0 when the running control
// plane answers on the loopback, 1 otherwise, an environment that cannot be used included (Docker reserves 2).
// Started with --version it prints the version it was built as (ProductVersion, X.Y.Z[-pre][+commit]) and exits 0.
// Started with --release-facts it prints its database schema and contract revisions as one JSON line (ReleaseFacts), for the
// release manifest, and exits 0. Neither reads the environment or opens anything.
// Started with --update-check it is the update gate the updater runs inside the container (UpdateCheckCommand): preflight
// <release.json> refuses an update that would break the install (3 to 8, one code per reason), snapshot prints the cameras
// recording, verify <version> [<snapshot>] says whether the new release runs and records again (0 or 1); 2 is a usage error.
// It reads the running control plane over the loopback and writes nothing.
if (args is ["--version"])
{
    await Console.Out.WriteLineAsync(ProductVersion.Current.ToString()).ConfigureAwait(false);
    return 0;
}

if (args is ["--release-facts"])
{
    await Console.Out.WriteLineAsync(ReleaseFacts.Json()).ConfigureAwait(false);
    return 0;
}

if (args is ["--health"])
{
    // Before any Build: the probe opens no database (the running process holds its lock) and makes no key.
    ControlOptions probed;
    try
    {
        probed = ControlOptions.FromEnvironment(Environment.GetEnvironmentVariable);
    }
    catch (ControlStartException error)
    {
        foreach (string problem in error.Problems)
        {
            await Console.Error.WriteLineAsync(problem).ConfigureAwait(false);
        }

        return 1;
    }

    return await HealthProbe.RunAsync(probed).ConfigureAwait(false);
}

if (args is ["--update-check", .. string[] check])
{
    // Like --health: before any Build, opening no database and making no key.
    ControlOptions probed;
    try
    {
        probed = ControlOptions.FromEnvironment(Environment.GetEnvironmentVariable);
    }
    catch (ControlStartException error)
    {
        foreach (string problem in error.Problems)
        {
            await Console.Error.WriteLineAsync(problem).ConfigureAwait(false);
        }

        return 1;
    }

    return await UpdateCheckCommand.RunAsync(check, Environment.GetEnvironmentVariable, probed.DataDirectory, new UpdateGateProbe(probed), new DataSpace(), Console.Out, Console.Error)
        .ConfigureAwait(false);
}

try
{
    ControlOptions options = ControlOptions.FromEnvironment(Environment.GetEnvironmentVariable);
    await using WebApplication app = ControlApp.Build(options);
    await ListenSetup.StartAsync(app).ConfigureAwait(false);
    return await ControlApp.WaitForStopAsync(app).ConfigureAwait(false);
}
catch (ControlStartException error)
{
    foreach (string problem in error.Problems)
    {
        await Console.Error.WriteLineAsync(problem).ConfigureAwait(false);
    }

    return 2;
}
