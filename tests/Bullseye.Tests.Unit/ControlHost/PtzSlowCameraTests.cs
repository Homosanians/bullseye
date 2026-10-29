using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The PTZ tap brief (2026-10-27), through the box's PTZ service on the real clock against the simulated camera, with every request to it held up as a slow camera
/// holds it (a Dahua takes a second and a half): what a press of each button sends, that a held press reaches the camera as one move until the release, and how many
/// of the camera's round trips a move and a change of direction cost (the in-process side of the camerasim PtzLatencyTests).
/// </summary>
public sealed partial class PtzSlowCameraTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly PtzHolder Person = PtzHolder.Session("admin");

    /// <summary>One request to the camera as it was sent, and when (from the rig's start).</summary>
    private sealed record Sent(string Name, string Body, TimeSpan At);

    /// <summary>Holds every request up by <paramref name="delay"/> before the camera sees it, as a slow camera's answer is, and keeps what was sent.</summary>
    private sealed class Slow(HttpMessageHandler inner, TimeSpan delay, ConcurrentQueue<Sent> sent, TimeProvider time, long origin) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            int start = body.IndexOf("<s:Body>", StringComparison.Ordinal) + "<s:Body>".Length;
            int end = body.IndexOfAny([' ', '>', '/'], start + 1);
            sent.Enqueue(new Sent(body[(start + 1)..end], body, time.GetElapsedTime(origin)));
            await Task.Delay(delay, time, cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-ptz-slow-" + Guid.NewGuid().ToString("N"));
        private readonly ControlDatabase _database;
        private readonly Meter _meter = new("Bullseye.Tests.PtzSlowCamera");
        private readonly PtzSessions _sessions;

        public Rig(SimulatedCamera camera, TimeSpan delay, TimeProvider? clock = null)
        {
            TimeProvider time = clock ?? TimeProvider.System;
            long origin = time.GetTimestamp();
            var responder = new OnvifResponder(camera, time);
            Directory.CreateDirectory(_directory);
            _database = ControlDatabase.Open(Path.Combine(_directory, "control.sqlite"));
            var cameras = new CameraStore(_database, new SecretBox(new byte[32], SecretPurposes.CameraCredential));
            cameras.Add(
                new CameraRecord("ptz", "Ptz", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", time.GetUtcNow()),
                new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10/main"), null));
            Settings = new SettingsStore(_database, time, _meter);
            var options = new PtzOptions { IdleHomeTimer = false };
            _sessions = new PtzSessions(
                async (target, token) =>
                {
                    var http = new HttpClient(new Slow(new SimulatedCameraHandler(responder), delay, Requests, time, origin));
                    var client = new OnvifClient(http, target.DeviceService, time, NullLogger<OnvifClient>.Instance);
                    await client.SyncClockAsync(token);
                    client.SetCredentials(target.UserName, target.Password);
                    OnvifPtz? ptz = await client.OpenPtzAsync(target.ProfileToken, token);
                    return ptz is null ? null : new OpenedPtz(ptz, http);
                },
                time,
                options);
            Service = new PtzService(
                cameras,
                new PtzStore(_database),
                _sessions,
                new PtzLeases(time),
                new PtzReadGate(time, new PtzOptions { ReadInterval = TimeSpan.Zero }),
                [],
                new NoPtzQuirkProfiles(),
                options,
                time,
                NullLoggerFactory.Instance,
                settings: Settings);
        }

        public PtzService Service { get; }

        public SettingsStore Settings { get; }

        public ConcurrentQueue<Sent> Requests { get; } = new();

        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync();
            _sessions.Dispose();
            _database.Dispose();
            _meter.Dispose();
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // The temporary folder is flushed on this machine anyway.
            }
        }
    }

    [GeneratedRegex("<PanTilt [^>]*x=\"(?<x>[^\"]+)\" y=\"(?<y>[^\"]+)\"")]
    private static partial Regex PanTiltPattern();

    [GeneratedRegex("<Zoom [^>]*x=\"(?<x>[^\"]+)\"")]
    private static partial Regex ZoomPattern();

    [GeneratedRegex("<Timeout>(?<t>[^<]+)</Timeout>")]
    private static partial Regex TimeoutPattern();

    private static double Number(Match match, string group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    /// <summary>The velocity a ContinuousMove asked of the camera: pan, tilt and zoom as the SOAP request has them.</summary>
    private static (double Pan, double Tilt, double Zoom, string Timeout) Velocity(string body)
    {
        Match panTilt = PanTiltPattern().Match(body);
        Match zoom = ZoomPattern().Match(body);
        Assert.True(panTilt.Success, "no PanTilt in the move: every element is sent, an axis at rest too");
        return (Number(panTilt, "x"), Number(panTilt, "y"), zoom.Success ? Number(zoom, "x") : 0, TimeoutPattern().Match(body).Groups["t"].Value);
    }

    /// <summary>The page's press of each button and of two held together (the eight directions), and the lens pair: what it asks for, at the default button speed.</summary>
    public static TheoryData<string, double, double, double> Presses => new()
    {
        { "up", 0, 0.5, 0 },
        { "down", 0, -0.5, 0 },
        { "left", -0.5, 0, 0 },
        { "right", 0.5, 0, 0 },
        { "up and left", -0.5, 0.5, 0 },
        { "up and right", 0.5, 0.5, 0 },
        { "down and left", -0.5, -0.5, 0 },
        { "down and right", 0.5, -0.5, 0 },
        { "zoom in", 0, 0, 0.5 },
        { "zoom out", 0, 0, -0.5 },
    };

    [Theory]
    [MemberData(nameof(Presses))]
    public async Task A_tap_of_each_direction_is_one_continuous_move_with_only_the_pressed_axes_signed_the_way_pressed_and_then_a_stop(string name, double pan, double tilt, double zoom)
    {
        await using var rig = new Rig(SimulatedCamera.PtzFull, TimeSpan.Zero);

        // The page's tap: the move as the button goes down (the lens buttons too go through the held move), the let-go Stop as it comes up.
        await rig.Service.MoveAsync("ptz", Person, pan, tilt, zoom, TimeSpan.FromSeconds(1), CancellationToken.None);
        await rig.Service.StopAsync("ptz", Person, letGo: true, CancellationToken.None);

        Sent[] ptz = [.. rig.Requests.Where(request => request.Name is "ContinuousMove" or "Stop" or "RelativeMove" or "AbsoluteMove")];
        Assert.Equal(["ContinuousMove", "Stop"], ptz.Select(request => request.Name));
        (double sentPan, double sentTilt, double sentZoom, string timeout) = Velocity(ptz[0].Body);
        Assert.DoesNotContain("\"-0\"", ptz[0].Body, StringComparison.Ordinal);
        Assert.True(Math.Sign(sentPan) == Math.Sign(pan), $"{name}: pan {sentPan}");
        Assert.True(Math.Sign(sentTilt) == Math.Sign(tilt), $"{name}: tilt {sentTilt}");
        Assert.True(Math.Sign(sentZoom) == Math.Sign(zoom), $"{name}: zoom {sentZoom}");
        Assert.Equal(Math.Abs(pan), Math.Abs(sentPan), 0.0001);
        Assert.Equal(Math.Abs(tilt), Math.Abs(sentTilt), 0.0001);
        Assert.Equal(Math.Abs(zoom), Math.Abs(sentZoom), 0.0001);
        Assert.Equal("PT5S", timeout);
        output.WriteLine($"{name}: {sentPan} {sentTilt} {sentZoom} {timeout}");
    }

    [Theory]
    [InlineData(1, 0, 0, -1)]
    [InlineData(0, 1, 1, 0)]
    public async Task The_axis_corrections_are_applied_once_to_a_press(double pan, double tilt, double expectedPan, double expectedTilt)
    {
        await using var rig = new Rig(SimulatedCamera.PtzFull, TimeSpan.Zero);
        rig.Settings.UpdateCamera("ptz", new Dictionary<string, JsonElement>
        {
            ["ptz.swap_axes"] = JsonDocument.Parse("true").RootElement,
            ["ptz.invert_pan"] = JsonDocument.Parse("true").RootElement,
        });

        await rig.Service.MoveAsync("ptz", Person, pan * 0.5, tilt * 0.5, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        await rig.Service.StopAsync("ptz", Person, letGo: true, CancellationToken.None);

        // Right, inverted, is left, and swapped goes in the tilt channel; up, swapped, goes in the pan channel, and the pan inversion is the person's left and right only.
        string body = rig.Requests.First(request => request.Name == "ContinuousMove").Body;
        (double sentPan, double sentTilt, _, _) = Velocity(body);
        Assert.DoesNotContain("\"-0\"", body, StringComparison.Ordinal);
        Assert.Equal(expectedPan * 0.5, sentPan, 0.0001);
        Assert.Equal(expectedTilt * 0.5, sentTilt, 0.0001);
    }

    /// <summary>Moves the manual clock on by <paramref name="span"/> in small steps, letting the work the box and the camera do between the steps run (real time only paces the steps; the clock decides what happens).</summary>
    private static async Task RunClockAsync(ManualTimeProvider time, TimeSpan span)
    {
        for (TimeSpan done = TimeSpan.Zero; done < span; done += ClockStep)
        {
            time.Advance(ClockStep);
            await Task.Delay(1);
        }
    }

    /// <summary>Runs the manual clock until <paramref name="task"/> ends (a bounded number of steps: a task that never ends fails the test instead of hanging it).</summary>
    private static async Task<T> RunClockUntilAsync<T>(ManualTimeProvider time, Task<T> task)
    {
        for (int step = 0; !task.IsCompleted; step++)
        {
            Assert.True(step < 1200, "the task did not end in a minute of the clock's time");
            await RunClockAsync(time, ClockStep);
        }

        return await task;
    }

    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task A_press_held_for_six_seconds_on_a_camera_that_takes_a_second_and_a_half_a_request_is_one_move_it_never_runs_out_of_until_the_stop()
    {
        // On the clock the test moves by hand: a busy machine that starves the page's loop for a second and a quarter would let the box's watchdog stop the camera,
        // as it should, and that is not what is measured here.
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 27, 8, 0, 0, TimeSpan.Zero));
        TimeSpan answer = TimeSpan.FromMilliseconds(1500);
        await using var rig = new Rig(SimulatedCamera.PtzFull, answer, time);
        // The session is opened first: what is measured is the hold, not the opening.
        await RunClockUntilAsync(time, rig.Service.MoveAsync("ptz", Person, -0.5, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None));
        await RunClockUntilAsync(time, rig.Service.StopAsync("ptz", Person, CancellationToken.None));
        rig.Requests.Clear();

        // The page: the move at once, resent every 300 ms with one in flight at most, each given up on after a second (as AbortSignal.timeout does).
        long heldFrom = time.GetTimestamp();
        Task? inFlight = null;
        while (time.GetElapsedTime(heldFrom) < TimeSpan.FromSeconds(6))
        {
            if (inFlight is null || inFlight.IsCompleted)
            {
                var abort = new CancellationTokenSource(TimeSpan.FromSeconds(1), time);
                inFlight = rig.Service.MoveAsync("ptz", Person, -0.5, 0, 0, TimeSpan.FromSeconds(1), abort.Token)
                    .ContinueWith(_ => abort.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            await RunClockAsync(time, TimeSpan.FromMilliseconds(300));
        }

        Sent[] beforeRelease = [.. rig.Requests];
        await RunClockUntilAsync(time, rig.Service.StopAsync("ptz", Person, letGo: true, CancellationToken.None));

        Sent[] moves = [.. beforeRelease.Where(request => request.Name == "ContinuousMove")];
        output.WriteLine(string.Join(Environment.NewLine, beforeRelease.Select(request => $"{request.At.TotalMilliseconds:F0} {request.Name} {(request.Name == "ContinuousMove" ? Velocity(request.Body).Timeout : string.Empty)}")));
        Assert.DoesNotContain(beforeRelease, request => request.Name == "Stop");
        Assert.NotEmpty(moves);
        Assert.All(moves, move => Assert.Equal("PT5S", Velocity(move.Body).Timeout));

        // Each refresh starts well inside the five seconds of the one before it, counted from its start (the camera's own count begins no earlier).
        Assert.All(moves.Zip(moves.Skip(1)), pair => Assert.True(pair.Second.At - pair.First.At < TimeSpan.FromSeconds(4.5), $"{pair.First.At} to {pair.Second.At}"));
        Assert.True(moves.Length <= 4, $"{moves.Length} moves in six seconds: the camera is sent the page's resends");
        Assert.Contains(rig.Requests, request => request.Name == "Stop");
    }

    [Fact]
    public async Task On_a_slow_camera_a_cold_move_opens_in_three_waves_of_requests_and_a_change_of_direction_waits_for_nothing_of_the_boxs_own()
    {
        TimeSpan answer = TimeSpan.FromMilliseconds(400);
        await using var rig = new Rig(SimulatedCamera.PtzFull, answer);

        var cold = Stopwatch.StartNew();
        await rig.Service.MoveAsync("ptz", Person, 1, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        TimeSpan coldTook = cold.Elapsed;
        await rig.Service.StopAsync("ptz", Person, CancellationToken.None);
        await rig.Service.MoveAsync("ptz", Person, 1, 0, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        var change = Stopwatch.StartNew();
        PtzActionResult changed = await rig.Service.MoveAsync("ptz", Person, 0, 1, 0, TimeSpan.FromSeconds(1), CancellationToken.None);
        TimeSpan changeTook = change.Elapsed;
        await rig.Service.StopAsync("ptz", Person, CancellationToken.None);

        output.WriteLine($"cold {coldTook.TotalMilliseconds:F0} ms, change {changeTook.TotalMilliseconds:F0} ms ({changed.Timing})");

        // The shape, not the wall time (a loaded machine stretches that): the clock, then the services together, then the profiles and the nodes together,
        // then the move. Requests that start within half a round trip of one another were asked together.
        Sent[] opening = [.. rig.Requests.TakeWhile(request => request.Name != "ContinuousMove")];
        var waves = new List<List<string>>();
        TimeSpan? waveStart = null;
        foreach (Sent request in opening)
        {
            if (waveStart is not { } start || request.At - start >= answer / 2)
            {
                waves.Add([]);
                waveStart = request.At;
            }

            waves[^1].Add(request.Name);
        }

        Assert.Equal(3, waves.Count);
        Assert.Equal(["GetSystemDateAndTime"], waves[0]);

        // The change of direction waits for nothing of the box's own: no lease, session or queue behind it.
        Assert.True(changed.Timing!.Queue + changed.Timing.Prepare < TimeSpan.FromMilliseconds(300), $"{changed.Timing}");
    }
}
