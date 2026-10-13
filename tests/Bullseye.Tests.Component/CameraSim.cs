using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Bullseye.Tests.Component;

/// <summary>
/// The simulator in tools/CameraSim, as these tests reach it. Addresses and the Compose
/// project come from the environment, so a copy on other ports can be used:
/// <c>BULLSEYE_CAMERASIM</c> (default <c>rtsp://127.0.0.1:8554</c>),
/// <c>BULLSEYE_CAMERASIM_BASIC</c> (default <c>rtsp://127.0.0.1:8555</c>) and
/// <c>COMPOSE_PROJECT_NAME</c> (default <c>camerasim</c>, what Compose names it when
/// started from its directory). The tests that pause the simulator restart it afterwards and
/// have Compose bring it up again, on the ports of those two addresses unless
/// <c>CAMERASIM_PORT</c> and <c>CAMERASIM_BASIC_PORT</c> say otherwise.
/// With <c>BULLSEYE_CAMERASIM_REQUIRED=1</c> a missing
/// simulator fails the tests instead of skipping them; CI sets it.
/// </summary>
internal static class CameraSim
{
    /// <summary>Test fixtures from tools/CameraSim/mediamtx.yml. They protect nothing.</summary>
    public const string User = "viewer";
    public const string Password = "sim-password";

    public const string HowToStart = "Start it with: docker compose -f tools/CameraSim/compose.yaml up --detach --wait";

    /// <summary>How often Compose is asked to bring the simulator up after a restart before the test fails.</summary>
    private const int RestartAttempts = 5;

    /// <summary>The server whose protected path asks for digest authentication. Open paths need no login.</summary>
    public static string DigestBase { get; } = Setting("BULLSEYE_CAMERASIM", "rtsp://127.0.0.1:8554").TrimEnd('/');

    /// <summary>The server whose protected path asks for basic authentication.</summary>
    public static string BasicBase { get; } = Setting("BULLSEYE_CAMERASIM_BASIC", "rtsp://127.0.0.1:8555").TrimEnd('/');

    public static string ComposeProject { get; } = Setting("COMPOSE_PROJECT_NAME", "camerasim");

    public static bool Required { get; } = Setting("BULLSEYE_CAMERASIM_REQUIRED", "0") is "1" or "true";

    private static Lazy<string?> Unreachable { get; } = new(() => WhyUnreachable(DigestBase) ?? WhyUnreachable(BasicBase));

    private static Lazy<string?> PauseImpossible { get; } = new(WhyPauseIsImpossible);

    /// <summary>Null when the simulator answers; otherwise why the tests that need it are skipped.</summary>
    public static string? SkipReason => Required ? null : Unreachable.Value;

    /// <summary>Null when the simulator's container can be paused from here; otherwise why not.</summary>
    public static string? PauseSkipReason => SkipReason ?? (Required ? null : PauseImpossible.Value);

    public static Uri Address(string path) => new($"{DigestBase}/{path}");

    public static Uri BasicAddress(string path) => new($"{BasicBase}/{path}");

    public static Task PauseAsync() => ComposeAsync("pause", "camera");

    public static Task UnpauseAsync() => ComposeAsync("unpause", "camera");

    /// <summary>
    /// Restarts the cameras and waits until they are healthy. After a pause the simulator's
    /// ffmpeg runs 5 percent fast until it has made up the lost time, which takes twenty times
    /// the length of the pause; a restart puts it back on the clock in seconds. The encoded
    /// clips are in a volume and are not made again.
    /// <para>
    /// Whether the restart command succeeded is not what counts: on a busy machine Docker has failed
    /// to start a container again ("bridge port not forwarding after 200ms") and left it stopped, and
    /// every test after that found no simulator. What counts is that the cameras are up and healthy
    /// afterwards, so "up" is asked for that, a few times over, and only that is judged.
    /// </para>
    /// </summary>
    public static async Task RestartAsync()
    {
        (_, string output) = await Task.Run(() => RunCompose("restart", "camera", "camera-basic"));
        for (int attempt = 1; attempt <= RestartAttempts; attempt++)
        {
            (int exitCode, string up) = await Task.Run(() => RunCompose("up", "--detach", "--wait"));
            if (exitCode == 0)
            {
                return;
            }

            output += $"\nup, attempt {attempt}: {up}";
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        Assert.Fail($"The simulator did not come back after a restart and {RestartAttempts} attempts to bring it up: {output}");
    }

    private static string Setting(string name, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    /// <summary>Asks the server for its options: anything else listening on the port is not the simulator.</summary>
    private static string? WhyUnreachable(string address)
    {
        var uri = new Uri(address);
        string unreachable = $"CameraSim is not reachable at {address}. {HowToStart}";
        try
        {
            using var client = new TcpClient();
            if (!client.ConnectAsync(uri.Host, uri.Port).Wait(TimeSpan.FromSeconds(2)))
            {
                return unreachable;
            }

            client.ReceiveTimeout = 2000;
            NetworkStream stream = client.GetStream();
            stream.Write(Encoding.ASCII.GetBytes($"OPTIONS {address} RTSP/1.0\r\nCSeq: 1\r\n\r\n"));
            byte[] answer = new byte[12];
            int read = stream.Read(answer);
            return Encoding.ASCII.GetString(answer, 0, read).StartsWith("RTSP/1.0 ", StringComparison.Ordinal) ? null : unreachable;
        }
        catch (Exception error) when (error is SocketException or IOException or AggregateException)
        {
            return unreachable;
        }
    }

    private static string? WhyPauseIsImpossible()
    {
        try
        {
            (int exitCode, string output) = RunCompose("ps", "--quiet", "camera");
            return exitCode == 0 && output.Trim().Length > 0
                ? null
                : $"Docker Compose project '{ComposeProject}' has no running CameraSim container to pause. " +
                    "Set COMPOSE_PROJECT_NAME to the project the simulator was started with.";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return "The docker command is not available, so the simulator cannot be paused.";
        }
    }

    private static async Task ComposeAsync(params string[] arguments)
    {
        (int exitCode, string output) = await Task.Run(() => RunCompose(arguments));
        Assert.True(exitCode == 0, $"docker compose {string.Join(' ', arguments)} failed: {output}");
    }

    /// <summary>
    /// Always names the project and the file. Other containers run on developer machines,
    /// and a bare "docker compose pause" in the wrong directory would stop the wrong ones.
    /// </summary>
    private static (int ExitCode, string Output) RunCompose(params string[] arguments)
    {
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in (string[])["compose", "--project-name", ComposeProject, "--file", ComposeFile(), .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        // The compose file takes the host ports from the environment. A copy on other ports that was
        // started from a shell with those set, while the tests were only given its addresses, would
        // otherwise be made again on the default ports by "up" after a restart: beside whatever
        // listens there, and out of reach of the tests. The addresses say which ports are meant.
        PublishAt(start, "CAMERASIM_PORT", DigestBase);
        PublishAt(start, "CAMERASIM_BASIC_PORT", BasicBase);

        // The ONVIF cameras are published as a range of eight ports from the first one's.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CAMERASIM_ONVIF_PORTS")))
        {
            start.Environment["CAMERASIM_ONVIF_PORTS"] = string.Create(CultureInfo.InvariantCulture, $"{OnvifSim.First.Port}-{OnvifSim.First.Port + 7}");
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start.");
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromMinutes(3)))
        {
            process.Kill(entireProcessTree: true);
            return (-1, "timed out");
        }

        return (process.ExitCode, output + errors.Result);
    }

    /// <summary>Tells Compose the host port of a server, taken from its address, unless the environment already names one.</summary>
    private static void PublishAt(ProcessStartInfo start, string variable, string address)
    {
        int port = new Uri(address).Port;
        if (port > 0 && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
        {
            start.Environment[variable] = port.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static string ComposeFile()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "tools", "CameraSim", "compose.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("tools/CameraSim/compose.yaml was not found above the test directory.");
    }
}

/// <summary>A test that needs the simulator. It is skipped, with the reason, when the simulator does not answer.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SimulatorFactAttribute : FactAttribute
{
    public SimulatorFactAttribute()
    {
        Skip = CameraSim.SkipReason;
    }
}

/// <summary>A test with cases that needs the simulator.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SimulatorTheoryAttribute : TheoryAttribute
{
    public SimulatorTheoryAttribute()
    {
        Skip = CameraSim.SkipReason;
    }
}

/// <summary>A test that also pauses the simulator's container, so it needs the docker command and the right project.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SimulatorPauseFactAttribute : FactAttribute
{
    public SimulatorPauseFactAttribute()
    {
        Skip = CameraSim.PauseSkipReason;
    }
}

/// <summary>
/// A test that sends a process SIGTERM, which Windows does not have: there the test is skipped,
/// and an orderly stop of the media core is checked by hand with Ctrl+C.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SimulatorUnixFactAttribute : FactAttribute
{
    public SimulatorUnixFactAttribute()
    {
        Skip = OperatingSystem.IsWindows() ? "SIGTERM cannot be sent on Windows." : CameraSim.SkipReason;
    }
}

/// <summary>
/// Every simulator test is in this collection, so they run one at a time: the pause test
/// stops the whole simulator, and the frame-rate checks need the machine to themselves.
/// </summary>
[CollectionDefinition(Name)]
public sealed class SimulatorTestGroup
{
    public const string Name = "CameraSim";
}
