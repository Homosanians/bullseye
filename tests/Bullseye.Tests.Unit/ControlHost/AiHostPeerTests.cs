using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Security;
using Bullseye.Tests.Unit.AiHost;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The control host's side of the link refuses an AI host it cannot prove: on the socket, a peer that is not the process the
/// supervisor started as the AI host; over TCP, a server that does not present the AI host's own certificate. Both against a
/// real AI host. The socket's kernel answer is replaced by a test's here; the component tests ask the kernel (Linux).
/// </summary>
public sealed class AiHostPeerTests : IDisposable
{
    private static readonly PeerCredentials ThisProcess = new(Environment.ProcessId, 1000, 1000);
    private readonly TempDirectory _directory = new();
    private readonly Meter _meter = new("test.ai.peer");

    public void Dispose()
    {
        _meter.Dispose();
        _directory.Dispose();
    }

    [UnixSocketFact]
    public async Task A_socket_whose_peer_is_not_the_ai_host_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(readPeer: _ => ThisProcess, uid: 1000);
        string pidFile = Path.Combine(_directory.Path, "bullseye-ai.pid");
        ControlOptions options = new()
        {
            DataDirectory = _directory.Path,
            KeyDirectory = rig.Keys,
            AiSocketPath = rig.SocketPath,
            AiPidFile = pidFile,
        };

        // The supervisor's pid file names another process as the AI host.
        await File.WriteAllTextAsync(pidFile, (Environment.ProcessId + 1).ToString(CultureInfo.InvariantCulture));
        await using (AiHostClient stranger = Client(options))
        {
            Assert.Null(await stranger.StatusAsync(CancellationToken.None));
            await Assert.ThrowsAsync<AiHostUnavailableException>(() => stranger.ApplyAsync(new AnalysisConfiguration { Version = 3 }, CancellationToken.None));
        }

        // The same socket, with the pid file naming the process that serves it: answered.
        await File.WriteAllTextAsync(pidFile, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        await using AiHostClient known = Client(options);
        Assert.NotNull(await known.StatusAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_server_without_the_ai_host_identity_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();
        string address = rig.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        // The control host's keys: the box's shared identity, and as the pin the public part of a certificate that is not the AI host's.
        string keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(keys);
        File.Copy(Path.Combine(rig.Keys, SharedIdentity.FileName), Path.Combine(keys, SharedIdentity.FileName));
        using (X509Certificate2 other = AiIdentity.LoadOrCreateCertificate(Path.Combine(_directory.Path, "elsewhere"), TimeProvider.System))
        {
            File.WriteAllBytes(Path.Combine(keys, AiIdentity.PinFileName), other.Export(X509ContentType.Cert));
        }

        ControlOptions options = new() { DataDirectory = _directory.Path, KeyDirectory = keys, AiAddress = new Uri(address) };
        await using (AiHostClient stranger = Client(options))
        {
            Assert.Null(await stranger.StatusAsync(CancellationToken.None));
            await Assert.ThrowsAsync<AiHostUnavailableException>(() => stranger.ApplyAsync(new AnalysisConfiguration { Version = 3 }, CancellationToken.None));
        }

        // With the AI host's own certificate as the pin, the same server is answered.
        File.Copy(Path.Combine(rig.Keys, AiIdentity.PinFileName), Path.Combine(keys, AiIdentity.PinFileName), overwrite: true);
        await using AiHostClient known = Client(options);
        Assert.NotNull(await known.StatusAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_server_that_presents_the_shared_identity_is_refused_even_when_it_is_pinned()
    {
        // An AI host started with the box's shared identity as its own certificate: its pin file then holds the shared certificate.
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync(prepareKeys: keys =>
        {
            using X509Certificate2 shared = SharedIdentity.LoadOrCreate(Path.Combine(keys, SharedIdentity.FileName), TimeProvider.System);
            File.Copy(Path.Combine(keys, SharedIdentity.FileName), Path.Combine(keys, AiIdentity.CertificateFileName));
        });
        string address = rig.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        ControlOptions options = new() { DataDirectory = _directory.Path, KeyDirectory = rig.Keys, AiAddress = new Uri(address) };

        await using AiHostClient client = Client(options);

        Assert.Null(await client.StatusAsync(CancellationToken.None));
    }

    [UnixSocketFact]
    public async Task Without_the_supervisors_pid_file_the_peer_on_the_socket_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(readPeer: _ => ThisProcess, uid: 1000);
        ControlOptions options = new()
        {
            DataDirectory = _directory.Path,
            KeyDirectory = rig.Keys,
            AiSocketPath = rig.SocketPath,
            AiPidFile = Path.Combine(_directory.Path, "no-such.pid"),
        };

        await using AiHostClient client = Client(options);

        Assert.Null(await client.StatusAsync(CancellationToken.None));
    }

    private AiHostClient Client(ControlOptions options)
    {
        var marker = new AnalysisSupervisorMarker(null, NullLogger.Instance);
        marker.Update(true);
        return new AiHostClient(options, marker, TimeProvider.System, NullLoggerFactory.Instance, _meter)
        {
            ReadPeer = _ => ThisProcess,
            ExpectedUid = 1000,
        };
    }
}
