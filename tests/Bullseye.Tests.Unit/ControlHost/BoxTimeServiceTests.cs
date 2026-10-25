using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The box's NTP status: asked every fifteen minutes, at once when the server changes, never waited for.</summary>
public sealed class BoxTimeServiceTests
{
    private sealed class CountingQuery
    {
        private int _asked;
        private readonly List<string> _servers = [];

        public int Asked => Volatile.Read(ref _asked);

        public IReadOnlyList<string> Servers => [.. _servers];

        public Func<NtpAnswer?> Answer { get; set; } = () => null;

        public Task<NtpAnswer?> AskAsync(string server, CancellationToken cancellation)
        {
            Interlocked.Increment(ref _asked);
            lock (_servers)
            {
                _servers.Add(server);
            }

            return Task.FromResult(Answer());
        }
    }

    private static async Task<(ClockRig Rig, CountingQuery Query)> StartAsync()
    {
        var query = new CountingQuery();
        ClockRig rig = await ClockRig.StartAsync(services =>
        {
            services.RemoveAll<NtpQuery>();
            services.AddSingleton<NtpQuery>(_ => query.AskAsync);
        });
        return (rig, query);
    }

    [Fact]
    public async Task The_status_is_unchecked_until_a_pass_and_then_follows_the_answer()
    {
        (ClockRig rig, CountingQuery query) = await StartAsync();
        await using ClockRig _ = rig;
        var service = rig.Host.Services.GetRequiredService<BoxTimeService>();
        query.Answer = () => new NtpAnswer(TimeSpan.FromSeconds(-2), rig.Time.GetUtcNow());

        BoxTimeFacts before = service.Snapshot();
        await service.PassAsync(CancellationToken.None);
        BoxTimeFacts after = service.Snapshot();

        Assert.Equal((NtpCheckState.Unchecked, (TimeSpan?)null, BoxTimeService.DefaultServer), (before.NtpState, before.NtpOffset, before.NtpServer));
        Assert.Equal((NtpCheckState.Ok, (TimeSpan?)TimeSpan.FromSeconds(-2), rig.Time.GetUtcNow()), (after.NtpState, after.NtpOffset, after.NtpAnsweredAt));
    }

    [Fact]
    public async Task The_server_is_asked_every_fifteen_minutes_and_not_more_often()
    {
        (ClockRig rig, CountingQuery query) = await StartAsync();
        await using ClockRig _ = rig;
        var service = rig.Host.Services.GetRequiredService<BoxTimeService>();

        await service.PassAsync(CancellationToken.None);
        rig.Time.Advance(TimeSpan.FromMinutes(14));
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(1, query.Asked);

        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await service.PassAsync(CancellationToken.None);
        Assert.Equal(2, query.Asked);
        Assert.Equal(NtpCheckState.NoAnswer, service.Snapshot().NtpState);
    }

    [Fact]
    public async Task A_new_server_is_asked_at_once_and_its_status_is_not_the_old_ones()
    {
        (ClockRig rig, CountingQuery query) = await StartAsync();
        await using ClockRig _ = rig;
        var service = rig.Host.Services.GetRequiredService<BoxTimeService>();
        query.Answer = () => new NtpAnswer(TimeSpan.FromMilliseconds(100), rig.Time.GetUtcNow());
        await service.PassAsync(CancellationToken.None);

        rig.SetGlobal(new SettingsLayer { ClockNtpServer = "ntp.example.org" });
        BoxTimeFacts changed = service.Snapshot();
        await service.PassAsync(CancellationToken.None);

        Assert.Equal(("ntp.example.org", NtpCheckState.Unchecked), (changed.NtpServer, changed.NtpState));
        Assert.Equal([BoxTimeService.DefaultServer, "ntp.example.org"], query.Servers);
        Assert.Equal(NtpCheckState.Ok, service.Snapshot().NtpState);
    }

    [Fact]
    public async Task A_query_that_throws_leaves_the_status_as_no_answer()
    {
        (ClockRig rig, CountingQuery query) = await StartAsync();
        await using ClockRig _ = rig;
        var service = rig.Host.Services.GetRequiredService<BoxTimeService>();
        query.Answer = () => throw new InvalidOperationException("The network is gone.");

        await service.PassAsync(CancellationToken.None);

        Assert.Equal(NtpCheckState.NoAnswer, service.Snapshot().NtpState);
    }
}
