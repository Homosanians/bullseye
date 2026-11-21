using System.Collections.Concurrent;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Passes the time of the host's clock to something that was made before the host: a simulated camera keeps the time the tests move, so
/// that what the camera reads and what the box reads are the same moment.
/// </summary>
internal sealed class LateTime : TimeProvider
{
    public TimeProvider Inner { get; set; } = System;

    public override DateTimeOffset GetUtcNow() => Inner.GetUtcNow();

    public override long GetTimestamp() => Inner.GetTimestamp();

    public override long TimestampFrequency => Inner.TimestampFrequency;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => Inner.CreateTimer(callback, state, dueTime, period);
}

/// <summary>
/// The control host in memory with simulated cameras behind its connector, on the host's clock (which the camera reads too), and a record of every
/// request that changes a camera's clock. The clock services are not running; a test runs a pass by hand.
/// </summary>
internal sealed class ClockRig : IAsyncDisposable
{
    public const string Login = "viewer";
    public const string Password = "sim-password";

    private readonly LateTime _late;
    private readonly ConcurrentDictionary<int, OnvifResponder> _responders = new();
    private readonly ConcurrentDictionary<int, bool> _silent = new();
    private readonly ConcurrentDictionary<int, bool> _hung = new();
    private readonly ConcurrentDictionary<int, bool> _restarts = new();
    private readonly ConcurrentDictionary<int, bool> _hangOnSet = new();
    private int _hangs;

    /// <summary>How many requests have reached a camera that hangs.</summary>
    public int Hangs => Volatile.Read(ref _hangs);
    private readonly ConcurrentQueue<string> _writes = new();

    private ClockRig(ControlHostFixture host, LateTime late)
    {
        Host = host;
        _late = late;
    }

    public ControlHostFixture Host { get; }

    public ManualTimeProvider Time => Host.Time;

    public CameraClockWatch Watch => Host.Services.GetRequiredService<CameraClockWatch>();

    public SettingsStore Settings => Host.Services.GetRequiredService<SettingsStore>();

    public CameraStore Cameras => Host.Services.GetRequiredService<CameraStore>();

    /// <summary>Every request that would change a camera's clock, time zone or NTP settings, as the camera received it.</summary>
    public IReadOnlyList<string> Writes => [.. _writes];

    public static async Task<ClockRig> StartAsync(Action<IServiceCollection>? services = null)
    {
        var late = new LateTime();
        ClockRig? rig = null;
        ControlHostFixture host = await ControlHostFixture.StartAsync(collection =>
        {
            collection.RemoveAll<OnvifConnector>();
            collection.AddSingleton<OnvifConnector>(_ => uri => rig!.HandlerFor(uri));
            services?.Invoke(collection);
        });
        rig = new ClockRig(host, late);
        late.Inner = host.Time;
        rig.Watch.Jitter = () => TimeSpan.Zero;
        rig.Watch.RetryJitter = () => TimeSpan.Zero;
        return rig;
    }

    /// <summary>The simulated camera answering at this port of a documentation address.</summary>
    public OnvifResponder Camera(int port) => _responders[port];

    public static Uri DeviceService(int port) => new($"http://192.0.2.77:{port}/onvif/device_service");

    /// <summary>Makes a camera of the box that a simulated camera answers for, with an ONVIF address of its own.</summary>
    public OnvifResponder AddCamera(string id, string name, SimulatedCamera simulated, int port)
    {
        // A camera made by Simulate keeps what was done to it.
        OnvifResponder responder = _responders.GetOrAdd(port, _ => new OnvifResponder(simulated, _late));
        Cameras.Add(
            new CameraRecord(id, name, simulated.Manufacturer, simulated.Model, "192.0.2.77", DeviceService(port), "main", "sub", Time.GetUtcNow()),
            new CameraSecret(Login, Password, new Uri("rtsp://192.0.2.77/main"), new Uri("rtsp://192.0.2.77/sub")));
        return responder;
    }

    /// <summary>Registers a simulated camera for an address without storing a camera (the camera being adopted).</summary>
    public OnvifResponder Simulate(SimulatedCamera simulated, int port)
    {
        var responder = new OnvifResponder(simulated, _late);
        _responders[port] = responder;
        return responder;
    }

    /// <summary>A camera that takes the request and answers nothing: as if it were off the network.</summary>
    public void Silence(int port, bool silent = true) => _silent[port] = silent;

    public void SetGlobal(SettingsLayer layer)
    {
        Assert.True(Settings.SaveGlobal(layer).IsSaved);
    }

    public void SetCamera(string id, SettingsLayer layer)
    {
        Assert.True(Settings.SaveCamera(id, layer).IsSaved);
    }

    /// <summary>A pass of the watch, and the wait for every look it started.</summary>
    public async Task PassAsync()
    {
        await Watch.PassAsync(CancellationToken.None);
        await Watch.WhenIdleAsync();
    }

    /// <summary>A pass of the watch that does not wait for the looks.</summary>
    public Task StartPassAsync() => Watch.PassAsync(CancellationToken.None);

    /// <summary>A camera that drops the connection on every write to its clock, as one that restarts when its time is set; reads still answer.</summary>
    public void RestartOnSet(int port, bool restarts = true) => _restarts[port] = restarts;

    /// <summary>A camera that answers reads but takes a write to its clock and never answers it, until the look is cut off. It counts in <see cref="Hangs"/>.</summary>
    public void HangOnSet(int port, bool hangs = true) => _hangOnSet[port] = hangs;

    /// <summary>A camera that takes the request and never answers, until the look is cut off.</summary>
    public void Hang(int port, bool hung = true) => _hung[port] = hung;

    /// <summary>Waits, without sleeping on a fixed time, until the condition holds.</summary>
    public static async Task UntilAsync(Func<bool> condition)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "the condition never held");
            await Task.Delay(5);
        }
    }

    private sealed class HangingHandler(Action started) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            started();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Not reached.");
        }
    }

    /// <summary>The alerts of <c>GET health</c> of these kinds.</summary>
    public async Task<IReadOnlyList<JsonElement>> AlertsAsync(params string[] kinds)
    {
        using HttpResponseMessage response = await Host.Client.GetAsync("api/v1/health");
        response.EnsureSuccessStatusCode();
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. document.RootElement.GetProperty("alerts").EnumerateArray().Where(alert => kinds.Contains(alert.GetProperty("kind").GetString())).Select(alert => alert.Clone())];
    }

    public async ValueTask DisposeAsync() => await Host.DisposeAsync();

    private HttpMessageHandler HandlerFor(Uri deviceService)
    {
        if (!_responders.TryGetValue(deviceService.Port, out OnvifResponder? responder))
        {
            return new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, _late)) { Unreachable = true };
        }

        if (_hung.TryGetValue(deviceService.Port, out bool hung) && hung)
        {
            return new HangingHandler(() => Interlocked.Increment(ref _hangs));
        }

        HttpMessageHandler camera = new SimulatedCameraHandler(responder) { Unreachable = _silent.TryGetValue(deviceService.Port, out bool silent) && silent };
        return new HookedHandler(camera, async (body, cancellation) =>
        {
            if (body.Contains("<SetSystemDateAndTime", StringComparison.Ordinal) || body.Contains("<SetNTP", StringComparison.Ordinal))
            {
                _writes.Enqueue(body);
                if (_restarts.TryGetValue(deviceService.Port, out bool restarts) && restarts)
                {
                    throw new HttpRequestException("Connection reset");
                }

                if (_hangOnSet.TryGetValue(deviceService.Port, out bool hangs) && hangs)
                {
                    Interlocked.Increment(ref _hangs);
                    await Task.Delay(Timeout.Infinite, cancellation);
                }
            }

            return null;
        });
    }
}
