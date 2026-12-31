using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Bullseye.Control.Host.Tokens;
using Bullseye.Control.Host.Updates;
using Bullseye.Tests.Unit.Media;
using Example;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bullseye.Tests.Component.ControlHost;

/// <summary>
/// The program that the documentation shows (<see cref="GateLight"/>, word for word) against the real control host on the loopback, with a
/// line between them that is cut. It is given what a person is given, an address and a token, and nothing of ours.
/// </summary>
public sealed class IntegrationClientTests : IAsyncLifetime, IDisposable
{
    private const string Gate = "gate", Yard = "yard";

    private static readonly TimeSpan Patient = TimeSpan.FromSeconds(60);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bullseye-component", Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private WebApplication _app = null!;
    private Line _line = null!;

    private OpenEvents Events => _app.Services.GetRequiredService<OpenEvents>();

    public async Task InitializeAsync()
    {
        var options = new ControlOptions
        {
            DataDirectory = Path.Combine(_root, "control"),
            WebRoot = Path.Combine(_root, "no-web"),
            RecordingsDirectory = Path.Combine(_root, "recordings"),
            UpdatesDirectory = Path.Combine(_root, "updates"),
            AiPidFile = Path.Combine(_root, "ai.pid"),
            AdminUser = "admin",
            AdminPassword = "sim-admin-password",
            BindAddress = IPAddress.Loopback,
            HttpPort = 0,
            HttpsPort = 0,

            // No certificate for the program to trust: what is tested is what it does, not how it trusts.
            PlainHttp = true,

            // Nobody is there.
            MediaCoreAddress = new Uri("https://127.0.0.1:1"),
        };
        _app = ControlApp.Build(options, WithoutNetwork, TextWriter.Null);
        await ListenSetup.StartAsync(_app);
        string bound = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(address => address.StartsWith("http://", StringComparison.Ordinal));
        _line = new Line(new Uri(bound).Port);
    }

    private void WithoutNetwork(WebApplicationBuilder builder)
    {
        builder.Services.RemoveAll<TimeProvider>();
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.RemoveAll<NtpQuery>();
        builder.Services.AddSingleton<NtpQuery>(_ => (_, _) => Task.FromResult<NtpAnswer?>(null));
        foreach (ServiceDescriptor schedule in builder.Services.Where(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType == typeof(UpdateCheckSchedule)).ToList())
        {
            builder.Services.Remove(schedule);
        }
    }

    public async Task DisposeAsync()
    {
        _line.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>After <see cref="DisposeAsync"/>, which xUnit calls first.</summary>
    public void Dispose()
    {
        _line.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Cleaned later.
        }
    }

    [Fact]
    public async Task The_documented_example_acts_on_a_live_car_and_not_on_one_from_three_hours_ago()
    {
        Channel<string> acted = Channel.CreateUnbounded<string>();
        using var stop = new CancellationTokenSource();
        Task program = new GateLight(_line.Address, NewToken(), Gate, async (id, cancellation) => await acted.Writer.WriteAsync(id, cancellation)).RunAsync(stop.Token);
        await StreamsAsync(1, program);
        BoxEvent first = Comes("the first car");
        Assert.Equal(first.Id, await NextAsync());

        _line.Cut();
        await StreamsAsync(0, program);
        _ = Comes("a car that came and went");
        Goes("a car that came and went");
        _ = Comes("a car that stayed");
        _time.StepWallClock(TimeSpan.FromHours(3));
        _ = Comes("a car that came just before the line was back");
        _line.Mend();
        await StreamsAsync(1, program);

        // It goes on from where it was, so what it missed is told to it, and it is the program that leaves it alone.
        Assert.StartsWith("GET /api/integration/v1/events/stream?after=", _line.Asked, StringComparison.Ordinal);

        // This one is told live: it was open when the line came back. Only its start says that it is no news.
        Goes("a car that stayed");
        _ = Comes("a car somewhere else", Yard);
        _ = Comes("a car that the camera itself saw", source: CameraEventSources.ProfileM);
        BoxEvent next = Comes("the next car");
        Changes("the next car");
        Goes("the next car");
        BoxEvent last = Comes("the last car");

        // Events come in the order they changed, so once the last car was acted on, everything before it was read.
        var after = new List<string>();
        while (after.LastOrDefault() != last.Id)
        {
            after.Add(await NextAsync());
        }

        Assert.Equal([next.Id, last.Id], after);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => program);

        async Task<string> NextAsync() => await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient);
    }

    [Fact]
    public async Task The_documented_example_ends_when_its_token_does()
    {
        Task program = new GateLight(_line.Address, NewToken(), Gate, (_, _) => Task.CompletedTask).RunAsync(CancellationToken.None);
        await StreamsAsync(1, program);

        AccessTokens tokens = _app.Services.GetRequiredService<AccessTokens>();
        Assert.NotNull(tokens.Revoke(Assert.Single(tokens.List()).Id));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => program.WaitAsync(Patient));
        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_for_programs_holds_the_tested_example_word_for_word()
    {
        string page = Path.Combine(Repository(), "docs", "src", "content", "docs", "api.md");
        string example = Path.Combine(Repository(), "tests", "Bullseye.Tests.Component", "ControlHost", "Examples", "GateLight.cs");

        Assert.True(File.Exists(page), $"{page} is missing.");
        string code = (await File.ReadAllTextAsync(example)).ReplaceLineEndings("\n");
        Assert.True(
            (await File.ReadAllTextAsync(page)).ReplaceLineEndings("\n").Contains($"\n```csharp\n{code}```\n", StringComparison.Ordinal),
            "docs/src/content/docs/api.md does not hold the example as it is tested. Copy the whole of tests/Bullseye.Tests.Component/ControlHost/Examples/GateLight.cs into its csharp block.");
    }

    private static string Repository()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Bullseye.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory.FullName;
    }

    private string NewToken()
    {
        UserRecord admin = Assert.Single(_app.Services.GetRequiredService<AccountStore>().ListUsers());
        return _app.Services.GetRequiredService<AccessTokens>().Create("Gate light", TokenRights.Read, null, null, admin.Id, admin.Name, out _)!.Value.Key;
    }

    // The way the server itself writes events: each is stored, and then the streams are told.
    private BoxEvent Comes(string car, string camera = Gate, string source = AnalysisSources.ServerAnalytics) =>
        Events.Ensure(source, CameraEventKinds.Vehicle, camera, car, EventSeverity.Info, "Seen");

    private void Changes(string car) => Events.Ensure(AnalysisSources.ServerAnalytics, CameraEventKinds.Vehicle, Gate, car, EventSeverity.Info, "Seen better");

    private void Goes(string car) => Assert.NotNull(Events.Close(AnalysisSources.ServerAnalytics, CameraEventKinds.Vehicle, Gate, car));

    /// <summary>Waits until the server has so many streams open. One is counted after its place in the journal is taken, so what is written then is live.</summary>
    private async Task StreamsAsync(int open, Task program)
    {
        ProgramStreams streams = _app.Services.GetRequiredService<ProgramStreams>();
        using var patience = new CancellationTokenSource(Patient);
        while (streams.Open != open)
        {
            if (program.IsCompleted)
            {
                await program;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    /// <summary>The network between the program and the server. While it is cut, whoever connects is hung up on.</summary>
    private sealed class Line : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _ends = [];
        private readonly Lock _gate = new();
        private readonly int _server;
        private bool _cut;

        public Line(int server)
        {
            _server = server;
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            _ = AcceptAsync();
        }

        public Uri Address { get; }

        /// <summary>The beginning of what was last asked over the line.</summary>
        public string Asked { get; private set; } = string.Empty;

        public void Cut()
        {
            lock (_gate)
            {
                _cut = true;
                _ends.ForEach(end => end.Dispose());
                _ends.Clear();
            }
        }

        public void Mend()
        {
            lock (_gate)
            {
                _cut = false;
            }
        }

        public void Dispose()
        {
            Cut();
            _listener.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (true)
            {
                TcpClient program;
                try
                {
                    program = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception error) when (error is SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = CarryAsync(program);
            }
        }

        private async Task CarryAsync(TcpClient program)
        {
            using TcpClient near = program;
            using var far = new TcpClient();
            lock (_gate)
            {
                if (_cut)
                {
                    return;
                }

                _ends.AddRange([near, far]);
            }

            try
            {
                await far.ConnectAsync(IPAddress.Loopback, _server);
                byte[] asked = new byte[4096];
                int length = await near.GetStream().ReadAsync(asked);
                Asked = Encoding.ASCII.GetString(asked, 0, length);
                await far.GetStream().WriteAsync(asked.AsMemory(0, length));
                await Task.WhenAny(near.GetStream().CopyToAsync(far.GetStream()), far.GetStream().CopyToAsync(near.GetStream()));
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // Cut, or one side hung up.
            }
        }
    }
}
