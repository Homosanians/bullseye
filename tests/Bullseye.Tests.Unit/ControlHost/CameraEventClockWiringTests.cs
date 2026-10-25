using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The camera event watch as the host wires it: dating events by the offset the real camera clock watch measured.</summary>
public sealed class CameraEventClockWiringTests
{
    private const int Port = 8581;

    [Fact]
    public async Task The_host_gives_the_event_watch_the_offsets_the_clock_watch_measured()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        rig.AddCamera("gate", "Gate", SimulatedCamera.EventsDrifting, Port);
        ICameraClockOffsets offsets = rig.Host.Services.GetRequiredService<ICameraClockOffsets>();
        Assert.Null(offsets.OffsetOf("gate"));

        await rig.PassAsync();

        TimeSpan offset = offsets.OffsetOf("gate")!.Value;
        Assert.InRange(offset.TotalSeconds, 11.5, 12.5);
    }

    [Fact]
    public async Task A_camera_with_a_known_offset_gets_its_events_dated_by_the_camera_clock()
    {
        await using ClockRig rig = await ClockRig.StartAsync(services => services.AddSingleton(new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero }));
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        OnvifResponder camera = rig.AddCamera("gate", "Gate", SimulatedCamera.EventsDrifting, Port);
        await rig.PassAsync();
        var watch = rig.Host.Services.GetRequiredService<CameraEventWatch>();
        var open = rig.Host.Services.GetRequiredService<OpenEvents>();
        try
        {
            watch.Pass();
            await ClockRig.UntilAsync(() => camera.CameraEvents.LiveSubscriptions == 1);

            DateTimeOffset heard = rig.Time.GetUtcNow();
            await camera.CameraEvents.RaiseAsync(SimEvent.Motion(true));
            await ClockRig.UntilAsync(() => open.Open().Any(e => e.Kind == CameraEventKinds.Motion));

            // The camera's stamp is 12 s ahead of the box's clock; corrected by the measured offset it is the moment it was raised.
            BoxEvent e = Assert.Single(open.Open(), e => e.Kind == CameraEventKinds.Motion);
            Assert.Equal(CameraEventData.FromCamera, e.Data[CameraEventData.TimeSource]);
            Assert.InRange((e.StartUtc - heard).TotalSeconds, -1, 0.001);
        }
        finally
        {
            await watch.StopLoopsAsync();
        }
    }

    [Fact]
    public async Task A_camera_whose_offset_is_not_known_yet_gets_its_events_dated_by_their_arrival()
    {
        await using ClockRig rig = await ClockRig.StartAsync(services => services.AddSingleton(new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero }));
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        OnvifResponder camera = rig.AddCamera("gate", "Gate", SimulatedCamera.EventsDrifting, Port);
        var watch = rig.Host.Services.GetRequiredService<CameraEventWatch>();
        var open = rig.Host.Services.GetRequiredService<OpenEvents>();
        try
        {
            watch.Pass();
            await ClockRig.UntilAsync(() => camera.CameraEvents.LiveSubscriptions == 1);

            await camera.CameraEvents.RaiseAsync(SimEvent.Motion(true));
            await ClockRig.UntilAsync(() => open.Open().Any(e => e.Kind == CameraEventKinds.Motion));

            BoxEvent e = Assert.Single(open.Open(), e => e.Kind == CameraEventKinds.Motion);
            Assert.Equal(CameraEventData.FromArrival, e.Data[CameraEventData.TimeSource]);
        }
        finally
        {
            await watch.StopLoopsAsync();
        }
    }
}
