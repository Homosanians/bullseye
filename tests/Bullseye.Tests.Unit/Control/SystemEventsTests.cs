using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

public sealed class SystemEventsTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Event_ids_sort_by_start_time()
    {
        using var random = RandomNumberGenerator.Create();
        string[] ids = [.. Enumerable.Range(0, 200).Select(i => EventIds.New(Start.AddMilliseconds(i * 7), random))];

        Assert.Equal(ids, ids.Order(StringComparer.Ordinal));
        Assert.Equal(200, ids.Distinct().Count());
    }

    [Fact]
    public void An_event_id_is_twelve_hex_digits_of_the_start_then_sixteen_random_ones_in_lower_case()
    {
        using var random = RandomNumberGenerator.Create();

        string id = EventIds.New(Start, random);

        Assert.Matches(new Regex("^[0-9a-f]{28}$"), id);
        Assert.Equal(Start.ToUnixTimeMilliseconds().ToString("x12", System.Globalization.CultureInfo.InvariantCulture), id[..12]);
    }

    [Fact]
    public void Two_ids_of_the_same_millisecond_differ()
    {
        using var random = RandomNumberGenerator.Create();

        Assert.NotEqual(EventIds.New(Start, random), EventIds.New(Start, random));
    }

    [Fact]
    public void The_system_source_and_its_kinds_have_the_names_the_contract_gives()
    {
        Assert.Equal("system", EventSources.System);
        Assert.Equal(
            ["camera_offline", "recorder_unreachable", "storage_problem", "access_token_expiring"],
            [SystemEventKinds.CameraOffline, SystemEventKinds.RecorderUnreachable, SystemEventKinds.StorageProblem, SystemEventKinds.AccessTokenExpiring]);
    }
}
