using System.Diagnostics.Metrics;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.AiHost;
using Bullseye.Tests.Unit.Media;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The client's time limits against a real AI host, whose answer a test holds back, on a clock the test moves.</summary>
public sealed class AiHostClientCallTests
{
    [Fact]
    public void The_apply_limit_is_longer_than_the_ai_hosts_wait_for_a_model_switch()
    {
        Assert.True(AiHostClient.ApplyTimeout > AnalysisRuntime.SwitchWait);
        Assert.True(AiHostClient.ApplyTimeout > AiHostClient.CallTimeout);
    }

    [Fact]
    public void A_tier2_call_and_its_read_grant_outlast_the_ai_hosts_longest_job()
    {
        TimeSpan longest = new Bullseye.Ai.Host.Tier2.Tier2Limits().SlowJobBound;
        Assert.True(AiHostClient.Tier2Timeout > longest);
        Assert.True(Bullseye.Control.Host.Tier2.ReadGrants.JobLifetime > AiHostClient.Tier2Timeout);
    }

    [Fact]
    public void The_offset_reads_the_grant_covers_are_the_ones_the_ai_host_makes()
    {
        Assert.Equal(Bullseye.Ai.Domain.Tier2.StreamOffset.MaxLag, Bullseye.Control.Domain.Tier2.StreamOffsets.MaxLag);
    }

    [Fact]
    public async Task An_apply_that_waits_on_a_slow_model_switch_brings_back_the_refused_model()
    {
        var held = new HeldApply();
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync(configure: builder =>
        {
            builder.Services.AddSingleton(held);
            builder.Services.AddGrpc(grpc => grpc.Interceptors.Add<HeldApply>());
        });
        string address = rig.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        using var meter = new Meter("test.ai.call");
        using var marker = new AnalysisSupervisorMarker(null, NullLogger.Instance);
        marker.Update(true);
        var options = new ControlOptions { DataDirectory = rig.Root, KeyDirectory = rig.Keys, AiAddress = new Uri(address) };
        await using var client = new AiHostClient(options, marker, time, NullLoggerFactory.Instance, meter);

        Task<ApplyAnalysisReply> applying = client.ApplyAsync(new AnalysisConfiguration { Version = 9, Model = "slow-model" }, CancellationToken.None);
        await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The AI host waits for the switch as long as it allows (SwitchWait), and then says the model was refused.
        time.Advance(AnalysisRuntime.SwitchWait);
        held.Release.TrySetResult(new ApplyAnalysisReply { AppliedVersion = 9, RefusedModel = "slow-model" });
        ApplyAnalysisReply reply = await applying.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("slow-model", reply.RefusedModel);
    }

    [Fact]
    public async Task A_replay_the_ai_host_refuses_as_malformed_comes_back_as_refused_not_unavailable()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();
        string address = rig.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var meter = new Meter("test.ai.replay");
        using var marker = new AnalysisSupervisorMarker(null, NullLogger.Instance);
        marker.UpdateReplay(true);
        var options = new ControlOptions { DataDirectory = rig.Root, KeyDirectory = rig.Keys, AiAddress = new Uri(address) };
        await using var client = new AiHostClient(options, marker, TimeProvider.System, NullLoggerFactory.Instance, meter);

        // A replay of no camera: the AI host answers InvalidArgument, which the API turns into its 422.
        var request = new ReplayRequest { ReplayId = "r1", Grant = "g", FromUnixMs = 1_000, ToUnixMs = 2_000, PrerollFromUnixMs = 1_000, Stream = "sub" };
        await Assert.ThrowsAsync<ReplayRefusedException>(async () =>
        {
            await foreach (ReplayBatch batch in client.ReplayAsync(request, CancellationToken.None))
            {
                Assert.Fail("A refused replay sends no batch.");
            }
        });
    }

    [Fact]
    public async Task A_call_on_a_channel_dropped_at_the_off_edge_comes_back_as_unavailable()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();
        string address = rig.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var meter = new Meter("test.ai.dropped");
        using var marker = new AnalysisSupervisorMarker(null, NullLogger.Instance);
        marker.Update(true);
        var options = new ControlOptions { DataDirectory = rig.Root, KeyDirectory = rig.Keys, AiAddress = new Uri(address) };

        // Between taking the channel and calling on it, the last camera goes off and on again: the channel taken is disposed.
        await using var client = new AiHostClient(options, marker, TimeProvider.System, NullLoggerFactory.Instance, meter)
        {
            BeforeCall = () =>
            {
                marker.Update(false);
                marker.Update(true);
            },
        };

        Assert.Null(await client.StatusAsync(CancellationToken.None));
        await Assert.ThrowsAsync<AiHostUnavailableException>(() => client.ApplyAsync(new AnalysisConfiguration { Version = 1 }, CancellationToken.None));
    }

    /// <summary>Holds the AI host's answer to Apply until the test gives one.</summary>
    private sealed class HeldApply : Interceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<ApplyAnalysisReply> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
        {
            if (request is not AnalysisConfiguration)
            {
                return await continuation(request, context);
            }

            Entered.TrySetResult();
            return (TResponse)(object)await Release.Task.WaitAsync(context.CancellationToken);
        }
    }
}
