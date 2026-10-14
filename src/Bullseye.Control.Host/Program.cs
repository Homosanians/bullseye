using Bullseye.Control.Host.Hosting;

// The control plane process: the API, the web app, and (later) the link to the media core.
// Everything it is started with comes from environment variables; see ControlOptions.
// Exit codes: 0 = stopped in order, 2 = it could not start (the reason is on standard error and in the log),
// a listener that cannot bind included. Where it listens: ListenSetup (HTTPS on 8443 and a redirect on 8080 by default).
try
{
    ControlOptions options = ControlOptions.FromEnvironment(Environment.GetEnvironmentVariable);
    await using WebApplication app = ControlApp.Build(options);
    await ListenSetup.StartAsync(app).ConfigureAwait(false);
    await app.WaitForShutdownAsync().ConfigureAwait(false);
    return 0;
}
catch (ControlStartException error)
{
    foreach (string problem in error.Problems)
    {
        await Console.Error.WriteLineAsync(problem).ConfigureAwait(false);
    }

    return 2;
}
