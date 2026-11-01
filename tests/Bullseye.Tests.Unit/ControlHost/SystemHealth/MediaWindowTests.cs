using Bullseye.Control.Host.SystemHealth;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost.SystemHealth;

public sealed class MediaWindowTests
{
    private const long Start = 1_800_000_000_000;

    [Fact]
    public void The_oldest_status_of_the_window_is_given_back()
    {
        var window = new MediaWindow();

        Assert.Null(window.Add(Start, Status(started: 1)));
        window.Add(Start + 5_000, Status(started: 1));
        MediaSample? oldest = window.Add(Start + 10_000, Status(started: 1));

        Assert.Equal(Start, oldest?.UnixMs);
    }

    [Fact]
    public void A_restart_inside_the_window_uses_only_the_statuses_after_it()
    {
        var window = new MediaWindow();
        window.Add(Start, Status(started: 1));
        window.Add(Start + 5_000, Status(started: 2));
        window.Add(Start + 10_000, Status(started: 2));

        MediaSample? oldest = window.Add(Start + 15_000, Status(started: 2));

        Assert.Equal(Start + 5_000, oldest?.UnixMs);
    }

    [Fact]
    public void Statuses_older_than_ten_minutes_are_dropped()
    {
        var window = new MediaWindow();
        window.Add(Start, Status(started: 1));
        window.Add(Start + 60_000, Status(started: 1));

        MediaSample? oldest = window.Add(Start + MediaWindow.SpanMs + 30_000, Status(started: 1));

        Assert.Equal(Start + 60_000, oldest?.UnixMs);
    }

    [Fact]
    public void It_keeps_at_most_its_capacity()
    {
        var window = new MediaWindow();
        for (int i = 0; i < MediaWindow.Capacity + 10; i++)
        {
            window.Add(Start + i, Status(started: 1));
        }

        MediaSample? oldest = window.Add(Start + MediaWindow.Capacity + 10, Status(started: 1));

        Assert.Equal(Start + 11, oldest?.UnixMs);
    }

    [Fact]
    public void A_media_core_that_did_not_answer_gives_nothing()
    {
        var window = new MediaWindow();
        window.Add(Start, Status(started: 1));

        Assert.Null(window.Add(Start + 5_000, null));
    }

    private static Wire.StatusReply Status(long started) => new() { StartedUnixMs = started };
}
