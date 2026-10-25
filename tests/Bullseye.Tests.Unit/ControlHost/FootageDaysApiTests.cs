using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The footage days route (Phase 1c, D9): the box's days in its zone, asked of the media core as buckets.</summary>
public sealed class FootageDaysApiTests
{
    private static readonly System.Net.IPAddress OtherBrowser = System.Net.IPAddress.Parse("192.0.2.32");

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        return host;
    }

    private static void SetZone(ControlHostFixture host, string zone) =>
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>($$"""{ "time.zone": "{{zone}}" }""")!);

    private static async Task<JsonElement> ProblemOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task The_days_are_the_boxs_days_in_its_zone()
    {
        await using ControlHostFixture host = await HostAsync();
        SetZone(host, "Europe/Berlin");
        Wire.FootageDaysRequest? asked = null;
        host.Media.FootageDays = request =>
        {
            asked = request;
            var reply = new Wire.FootageDaysReply();
            reply.Days.Add(new Wire.FootageDay
            {
                Streams =
                {
                    new Wire.FootageDayStream { Role = Wire.StreamRole.Main, RecordedMs = 3_600_000, Holes = 2, DroppedMs = 500, FirstUnixMs = 1_792_900_000_000, LastUnixMs = 1_792_903_600_000 },
                },
            });
            reply.Days.Add(new Wire.FootageDay());
            return reply;
        };

        JsonElement answer = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/footage/days?from=2026-10-25&to=2026-10-26")).RootElement;

        Assert.Equal("gate", asked!.CameraId);
        Assert.Equal(
            [new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 25, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 26, 23, 0, 0, TimeSpan.Zero)],
            [.. asked.BoundariesUnixMs.Select(DateTimeOffset.FromUnixTimeMilliseconds)]);
        Assert.Equal("Europe/Berlin", answer.GetProperty("zone").GetString());
        JsonElement days = answer.GetProperty("days");
        Assert.Equal(2, days.GetArrayLength());
        Assert.Equal("2026-10-25", days[0].GetProperty("date").GetString());
        Assert.Equal((new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 25, 23, 0, 0, TimeSpan.Zero)), (days[0].GetProperty("start").GetDateTimeOffset(), days[0].GetProperty("end").GetDateTimeOffset()));
        JsonElement main = days[0].GetProperty("streams")[0];
        Assert.Equal(("main", 3_600_000L, 2, 500L), (main.GetProperty("role").GetString(), main.GetProperty("recordedMs").GetInt64(), main.GetProperty("holes").GetInt32(), main.GetProperty("droppedMs").GetInt64()));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_792_900_000_000), main.GetProperty("first").GetDateTimeOffset());
    }

    [Fact]
    public async Task Both_stream_roles_are_in_every_day()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.FootageDays = _ => new Wire.FootageDaysReply
        {
            Days = { new Wire.FootageDay { Streams = { new Wire.FootageDayStream { Role = Wire.StreamRole.Sub, RecordedMs = 1_000, FirstUnixMs = 5, LastUnixMs = 1_005 } } } },
        };

        JsonElement answer = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/footage/days?from=2026-10-23&to=2026-10-24")).RootElement;

        foreach (JsonElement day in answer.GetProperty("days").EnumerateArray())
        {
            Assert.Equal(["main", "sub"], day.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("role").GetString()));
        }

        // A role without footage has zeros and no moments; the second day was not answered at all.
        JsonElement empty = answer.GetProperty("days")[1].GetProperty("streams")[0];
        Assert.Equal((0L, JsonValueKind.Null, JsonValueKind.Null), (empty.GetProperty("recordedMs").GetInt64(), empty.GetProperty("first").ValueKind, empty.GetProperty("last").ValueKind));
    }

    [Fact]
    public async Task A_live_only_user_is_refused_the_footage_days()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.FootageDays = _ => throw new InvalidOperationException("the media core must not be asked");
        HttpClient ben = host.NewBrowser(OtherBrowser, out _);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);

        using HttpResponseMessage response = await ben.GetAsync("api/v1/devices/gate/footage/days?from=2026-10-23&to=2026-10-23");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_camera_out_of_scope_is_refused_like_coverage()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.FootageDays = _ => throw new InvalidOperationException("the media core must not be asked");
        HttpClient vic = host.NewBrowser(OtherBrowser, out _);
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        using HttpResponseMessage days = await vic.GetAsync("api/v1/devices/yard/footage/days?from=2026-10-23&to=2026-10-23");
        using HttpResponseMessage coverage = await vic.GetAsync("api/v1/devices/yard/coverage?from=2026-10-23T00:00:00Z&to=2026-10-23T01:00:00Z");
        using HttpResponseMessage unknown = await host.Client.GetAsync("api/v1/devices/shed/footage/days?from=2026-10-23&to=2026-10-23");

        Assert.Equal(HttpStatusCode.Forbidden, days.StatusCode);
        Assert.Equal(coverage.StatusCode, days.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task More_than_31_days_is_a_422_on_to()
    {
        await using ControlHostFixture host = await HostAsync();
        int asked = 0;
        host.Media.FootageDays = request =>
        {
            asked++;
            return new Wire.FootageDaysReply();
        };

        using HttpResponseMessage longest = await host.Client.GetAsync("api/v1/devices/gate/footage/days?from=2026-10-01&to=2026-10-31");
        using HttpResponseMessage longer = await host.Client.GetAsync("api/v1/devices/gate/footage/days?from=2026-10-01&to=2026-11-01");
        JsonElement problem = await ProblemOf(longer);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity, 1), (longest.StatusCode, longer.StatusCode, asked));
        Assert.Equal(Problems.Validation, problem.GetProperty("type").GetString());
        Assert.Equal(("to", "At most 31 days."), (problem.GetProperty("errors")[0].GetProperty("path").GetString(), problem.GetProperty("errors")[0].GetProperty("message").GetString()));
    }

    [Theory]
    [InlineData("to=2026-10-23", "from")]
    [InlineData("from=yesterday&to=2026-10-23", "from")]
    [InlineData("from=2026-10-23", "to")]
    [InlineData("from=2026-10-23&to=2026-10-23T08:00:00Z", "to")]
    [InlineData("from=2026-10-23&to=2026-10-22", "to")]
    [InlineData("from=1999-12-31&to=2000-01-01", "from")]
    [InlineData("from=3000-01-01&to=3000-01-02", "from")]
    public async Task A_date_that_cannot_be_read_is_a_422_on_that_field_before_the_media_core_is_asked(string query, string field)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.FootageDays = _ => throw new InvalidOperationException("the media core must not be asked");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/days?" + query);
        JsonElement problem = await ProblemOf(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_date_that_is_not_a_date_says_what_one_looks_like()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/days?from=soon&to=2026-10-23");
        JsonElement problem = await ProblemOf(response);

        Assert.Equal("Must be a date such as 2026-10-23.", problem.GetProperty("errors")[0].GetProperty("message").GetString());
    }

    [Fact]
    public async Task The_media_core_away_is_503()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Down = true;

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/days?from=2026-10-23&to=2026-10-23");
        JsonElement problem = await ProblemOf(response);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.MediaUnavailable), (response.StatusCode, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_media_core_too_old_to_know_the_call_is_503()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.FootageDays = _ => throw new MediaUnavailableException("The media core did not answer (Unimplemented).");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/days?from=2026-10-23&to=2026-10-23");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_date_the_zone_skips_has_no_day_and_the_media_core_gets_no_equal_boundaries()
    {
        await using ControlHostFixture host = await HostAsync();
        SetZone(host, "Pacific/Apia");
        Wire.FootageDaysRequest? asked = null;
        host.Media.FootageDays = request =>
        {
            asked = request;
            return new Wire.FootageDaysReply();
        };

        JsonElement answer = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/devices/gate/footage/days?from=2011-12-29&to=2011-12-31")).RootElement;

        Assert.Equal(2, answer.GetProperty("days").GetArrayLength());
        Assert.Equal(3, asked!.BoundariesUnixMs.Count);
        Assert.Equal(asked.BoundariesUnixMs.Count, asked.BoundariesUnixMs.Distinct().Count());
    }

    [Fact]
    public async Task Without_a_session_the_footage_days_answer_401()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices/gate/footage/days?from=2026-10-23&to=2026-10-23");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
