using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Time;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The box's time and the camera clocks over the API (Task 34).</summary>
public sealed class TimeApiTests
{
    private const int Port = 8581;

    private static readonly string[] Unset = ["zoneTakenAs", "lastSetAt", "problem"];

    private static readonly string[] ClockKeys = ["cameraId", "mode", "state", "offsetMs", "measuredAt", "zoneTakenAs", "lastSetAt", "problem"];

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static SimulatedCamera Behind(int seconds) => SimulatedCamera.Cam1 with { ClockOffset = TimeSpan.FromSeconds(seconds) };

    private sealed class RecordedAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry)
        {
            lock (Entries)
            {
                Entries.Add(entry);
            }
        }
    }

    private static Task<ClockRig> StartAsync(RecordedAudit? audit = null, NtpAnswer? ntp = null) => ClockRig.StartAsync(services =>
    {
        if (audit is not null)
        {
            services.RemoveAll<IAuditLog>();
            services.AddSingleton<IAuditLog>(audit);
        }

        if (ntp is not null)
        {
            services.RemoveAll<NtpQuery>();
            services.AddSingleton<NtpQuery>(_ => (_, _) => Task.FromResult<NtpAnswer?>(ntp));
        }
    });

    [Fact]
    public async Task The_box_time_has_the_zone_the_formats_and_an_ntp_status_that_is_unchecked_until_the_server_answers()
    {
        await using ClockRig rig = await StartAsync(ntp: new NtpAnswer(TimeSpan.FromMilliseconds(250), new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)));
        await rig.Host.SignInAsync();
        rig.SetGlobal(new SettingsLayer { TimeZone = "Europe/Berlin", TimeClockFormat = ClockFormat.H12, TimeDateFormat = DateFormat.Mdy, ClockNtpServer = "ntp.example.com" });

        JsonElement before = await JsonAsync(await rig.Host.Client.GetAsync("api/v1/time"));
        await rig.Host.Services.GetRequiredService<BoxTimeService>().PassAsync(CancellationToken.None);
        JsonElement after = await JsonAsync(await rig.Host.Client.GetAsync("api/v1/time"));

        Assert.Equal(["zone", "clockFormat", "dateFormat", "now", "ntp"], before.EnumerateObject().Select(property => property.Name));
        Assert.Equal(("Europe/Berlin", "12h", "mdy"), (before.GetProperty("zone").GetString(), before.GetProperty("clockFormat").GetString(), before.GetProperty("dateFormat").GetString()));
        Assert.Equal(rig.Time.GetUtcNow(), before.GetProperty("now").GetDateTimeOffset());
        JsonElement unchecked_ = before.GetProperty("ntp");
        Assert.Equal(["server", "state", "offsetMs", "answeredAt"], unchecked_.EnumerateObject().Select(property => property.Name));
        Assert.Equal(("ntp.example.com", "unchecked", JsonValueKind.Null, JsonValueKind.Null), (unchecked_.GetProperty("server").GetString(), unchecked_.GetProperty("state").GetString(), unchecked_.GetProperty("offsetMs").ValueKind, unchecked_.GetProperty("answeredAt").ValueKind));
        JsonElement answered = after.GetProperty("ntp");
        Assert.Equal(("ok", 250L), (answered.GetProperty("state").GetString(), answered.GetProperty("offsetMs").GetInt64()));
    }

    [Fact]
    public async Task With_no_ntp_server_set_the_status_is_about_the_public_pool_and_a_server_that_is_silent_says_so()
    {
        await using ClockRig rig = await StartAsync();
        await rig.Host.SignInAsync();

        await rig.Host.Services.GetRequiredService<BoxTimeService>().PassAsync(CancellationToken.None);
        JsonElement time = await JsonAsync(await rig.Host.Client.GetAsync("api/v1/time"));

        JsonElement ntp = time.GetProperty("ntp");
        Assert.Equal((BoxTimeService.DefaultServer, "no-answer"), (ntp.GetProperty("server").GetString(), ntp.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task A_camera_clock_has_the_shape_of_the_contract()
    {
        await using ClockRig rig = await StartAsync();
        await rig.Host.SignInAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.SetCamera("gate", new SettingsLayer { ClockSync = ClockSyncMode.Off });
        await rig.PassAsync();

        using HttpResponseMessage response = await rig.Host.Client.GetAsync("api/v1/devices/gate/clock");
        JsonElement clock = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ClockKeys, clock.EnumerateObject().Select(property => property.Name));
        Assert.Equal(("gate", "off", "drifting", 12_000L), (clock.GetProperty("cameraId").GetString(), clock.GetProperty("mode").GetString(), clock.GetProperty("state").GetString(), clock.GetProperty("offsetMs").GetInt64()));
        Assert.Equal(rig.Time.GetUtcNow(), clock.GetProperty("measuredAt").GetDateTimeOffset());
        Assert.All(Unset, name => Assert.Equal(JsonValueKind.Null, clock.GetProperty(name).ValueKind));
    }

    [Fact]
    public async Task A_camera_that_is_not_there_has_no_clock()
    {
        await using ClockRig rig = await StartAsync();
        await rig.Host.SignInAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await rig.Host.Client.GetAsync("api/v1/devices/nobody/clock")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Host.Client.PostAsync("api/v1/devices/nobody/clock/sync", null)).StatusCode);
    }

    [Fact]
    public async Task A_user_without_Live_on_the_camera_is_refused_its_clock()
    {
        await using ClockRig rig = await StartAsync();
        rig.AddCamera("gate", "Gate", Behind(0), Port);
        rig.AddCamera("yard", "Yard", Behind(0), Port + 1);
        using HttpClient vic = rig.Host.NewBrowser();
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(rig.Host, vic);

        using HttpResponseMessage inScope = await vic.GetAsync("api/v1/devices/gate/clock");
        using HttpResponseMessage outside = await vic.GetAsync("api/v1/devices/yard/clock");
        using HttpResponseMessage time = await vic.GetAsync("api/v1/time");

        // The box answers a camera outside the view scope as it does on every device route: refused, with nothing of the camera in it.
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.OK), (inScope.StatusCode, outside.StatusCode, time.StatusCode));
        Assert.DoesNotContain("yard", await outside.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sync_sets_the_camera_now_answers_with_its_clock_and_is_audited()
    {
        var audit = new RecordedAudit();
        await using ClockRig rig = await StartAsync(audit);
        await rig.Host.SignInAsync();
        OnvifResponder sim = rig.AddCamera("gate", "Front Gate", Behind(12), Port);
        await rig.PassAsync();
        sim.CameraClock.Offset = TimeSpan.FromSeconds(9);

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/clock/sync", null);
        JsonElement clock = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("box", "in-sync", 0L, "posix-rule"), (clock.GetProperty("mode").GetString(), clock.GetProperty("state").GetString(), clock.GetProperty("offsetMs").GetInt64(), clock.GetProperty("zoneTakenAs").GetString()));
        Assert.Equal(rig.Time.GetUtcNow(), clock.GetProperty("lastSetAt").GetDateTimeOffset());
        Assert.Equal(TimeSpan.Zero, sim.CameraClock.Offset);
        AuditEntry entry = Assert.Single(audit.Entries, item => item.Action == AuditActions.DeviceChanged);
        Assert.Equal((AuditActions.DeviceChanged, "gate", "admin synced the clock of Front Gate."), (entry.Action, entry.CameraId, entry.Description));
    }

    [Fact]
    public async Task A_sync_that_the_camera_refuses_answers_with_the_refusal_in_the_boxs_words()
    {
        await using ClockRig rig = await StartAsync();
        await rig.Host.SignInAsync();
        rig.AddCamera("gate", "Gate", SimulatedCamera.Cam1 with { RefuseClockSet = true }, Port);

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/clock/sync", null);
        JsonElement clock = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("refused", ClockProblems.LoginNotAllowed), (clock.GetProperty("state").GetString(), clock.GetProperty("problem").GetString()));
    }

    [Fact]
    public async Task Sync_on_a_camera_in_mode_off_is_409_and_writes_nothing()
    {
        var audit = new RecordedAudit();
        await using ClockRig rig = await StartAsync(audit);
        await rig.Host.SignInAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.SetCamera("gate", new SettingsLayer { ClockSync = ClockSyncMode.Off });

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/clock/sync", null);
        JsonElement problem = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:clock-sync-off", problem.GetProperty("type").GetString());
        Assert.Empty(rig.Writes);
        Assert.DoesNotContain(audit.Entries, item => item.Action == AuditActions.DeviceChanged);
        Assert.Equal(TimeSpan.FromSeconds(12), rig.Camera(Port).CameraClock.Offset);
    }

    [Fact]
    public async Task Only_a_user_who_may_edit_the_camera_may_sync_it()
    {
        await using ClockRig rig = await StartAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        using HttpClient vic = rig.Host.NewBrowser();
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(rig.Host, vic);
        using HttpClient ed = rig.Host.NewBrowser();
        await ScopedUser.Editor("ed", "gate").SignInAsync(rig.Host, ed);

        using HttpResponseMessage viewer = await vic.PostAsync("api/v1/devices/gate/clock/sync", null);
        using HttpResponseMessage editor = await ed.PostAsync("api/v1/devices/gate/clock/sync", null);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK), (viewer.StatusCode, editor.StatusCode));
        Assert.Single(rig.Writes);
    }
}
