using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>The <c>events</c> command against a camera that is not there, and one that puts a host and a login into what it says.</summary>
public class ProbeEventsTests
{
    private const string Host = "192.0.2.10";
    private const string User = "userb-the-installer";
    private const string Password = "Zx81-kettle-drum";

    [Fact]
    public void The_events_word_asks_for_the_events_command_only_as_the_first_argument()
    {
        Assert.True(ProbeOptions.Parse(["events", "192.0.2.10"]).Events);
        Assert.False(ProbeOptions.Parse(["192.0.2.10", "events"]).Events);
        Assert.False(ProbeOptions.Parse([]).Events);
        Assert.Contains("events", ProbeOptions.Usage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_events_command_prints_the_manufacturer_topic_paths_and_item_names()
    {
        var reading = new EventsReading(
            true,
            true,
            [new AdvertisedTopic("RuleEngine/CellMotionDetector/Motion", true, ["VideoSourceConfigurationToken"], ["IsMotion"])],
            [new CameraNotification("tns1:RuleEngine/CellMotionDetector/Motion", null, PropertyOperation.Changed, [new("VideoSourceConfigurationToken", "VALUE-ONE")], [new("IsMotion", "VALUE-TWO")])]);

        (int exit, string output, string error) = await RunAsync(reading, "Acme");

        Assert.Equal(0, exit);
        Assert.Contains("| camera 1 | Acme | Dome-4 | PullPoint accepted |", output, StringComparison.Ordinal);
        Assert.Contains("| camera 1 | RuleEngine/CellMotionDetector/Motion | property | VideoSourceConfigurationToken | IsMotion |", output, StringComparison.Ordinal);
        Assert.Contains("| camera 1 | tns1:RuleEngine/CellMotionDetector/Motion | Changed | VideoSourceConfigurationToken | IsMotion |", output, StringComparison.Ordinal);
        Assert.DoesNotContain("VALUE-ONE", output + error, StringComparison.Ordinal);
        Assert.DoesNotContain("VALUE-TWO", output + error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_that_puts_its_host_and_a_login_into_a_topic_gets_them_scrubbed()
    {
        var reading = new EventsReading(
            true,
            true,
            [new AdvertisedTopic($"Weird/{Host}/{User}:{Password}", false, [$"item@{Host}"], [Password])],
            [new CameraNotification($"tns1:Weird/rtsp://{User}:{Password}@{Host}:554/x", null, PropertyOperation.None, [], [])]);

        (int exit, string output, string error) = await RunAsync(reading, $"Acme {Host} {User}");

        Assert.Equal(0, exit);
        foreach (string secret in new[] { Host, User, Password })
        {
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_camera_with_no_events_service_is_said_to_have_none()
    {
        (int exit, string output, _) = await RunAsync(new EventsReading(false, false, [], []), "Acme");

        Assert.Equal(0, exit);
        Assert.Contains("no events service", output, StringComparison.Ordinal);
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(EventsReading reading, string manufacturer)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var seams = new ProbeSeams
        {
            Discover = (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([new DiscoveredDevice(new Uri($"http://{Host}/onvif/device_service"), "Acme", "Dome-4")]),
            AskLogin = () => new ProbeLogin(User, Password),
            OpenCamera = (_, _, _) => throw new InvalidOperationException("The events command opens no stream."),
            WatchStreams = _ => throw new InvalidOperationException("The events command watches no stream."),
            OpenEvents = (_, _, _) => new FakeEvents(reading, manufacturer),
            EventsListenFor = TimeSpan.Zero,
        };

        int exit = await new ProbeRun(ProbeOptions.Parse(["events"]), seams, output, error).RunAsync(CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class FakeEvents(EventsReading reading, string manufacturer) : IEventsSession
    {
        public Task<DeviceInformation> LogInAsync(CancellationToken cancellation) =>
            Task.FromResult(new DeviceInformation(manufacturer, "Dome-4", "1.0"));

        public Task<EventsReading> ReadEventsAsync(TimeSpan listenFor, CancellationToken cancellation) => Task.FromResult(reading);

        public void Dispose()
        {
        }
    }
}
