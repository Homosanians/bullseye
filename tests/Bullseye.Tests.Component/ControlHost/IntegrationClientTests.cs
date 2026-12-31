using System.Diagnostics;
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

        // Asked so often, a test soon knows what the program has read (ReadAsync).
        builder.Services.RemoveAll<StreamPing>();
        builder.Services.AddSingleton(StreamPing.Default with { Interval = TimeSpan.FromMilliseconds(200) });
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
        Assert.StartsWith("GET /api/integration/v1/events/stream?after=", _line.Asked[^1], StringComparison.Ordinal);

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
    public async Task The_documented_example_leaves_a_car_that_waited_too_long_for_its_turn()
    {
        Channel<string> acted = Channel.CreateUnbounded<string>();
        using var release = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();

        // It gives nothing back that could be waited for, so the example's own time limit does not let the next one in.
        Task program = Task.Run(() => new GateLight(_line.Address, NewToken(), Gate, (id, _) =>
        {
            acted.Writer.TryWrite(id);
            release.Wait(Patient, CancellationToken.None);
            return Task.CompletedTask;
        }).RunAsync(stop.Token));
        await StreamsAsync(1, program);
        BoxEvent first = Comes("the first car");
        Assert.Equal(first.Id, await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient));

        // News by a tenth of a second when it is told. Once the program has read it, that is over in any case.
        await ReadAsync(Comes("a car that waits too long", start: _time.GetUtcNow() - TimeSpan.FromSeconds(59.9)));
        await Task.Delay(TimeSpan.FromSeconds(1));
        BoxEvent fresh = Comes("a car that has just come");
        release.Set();

        Assert.Equal(fresh.Id, await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => program);
    }

    [Fact]
    public async Task The_documented_example_goes_on_after_work_that_hangs()
    {
        Channel<string> acted = Channel.CreateUnbounded<string>();
        var never = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        Task program = new GateLight(_line.Address, NewToken(), Gate, (id, _) =>
        {
            acted.Writer.TryWrite(id);
            return never.Task;
        }).RunAsync(stop.Token);
        await StreamsAsync(1, program);

        foreach (string car in (string[])["the first car", "the next car"])
        {
            Assert.Equal(Comes(car).Id, await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient));
        }

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => program);
    }

    [Fact]
    public async Task The_documented_example_goes_on_after_work_that_failed()
    {
        Channel<string> acted = Channel.CreateUnbounded<string>();
        using var stop = new CancellationTokenSource();
        Task program = new GateLight(_line.Address, NewToken(), Gate, (id, _) =>
        {
            acted.Writer.TryWrite(id);
            throw new InvalidOperationException("The light does not answer.");
        }).RunAsync(stop.Token);
        await StreamsAsync(1, program);

        foreach (string car in (string[])["the first car", "the next car"])
        {
            Assert.Equal(Comes(car).Id, await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient));
        }

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => program);
    }

    [Fact]
    public async Task The_documented_example_does_nothing_that_was_waiting_once_its_token_is_refused()
    {
        Channel<string> acted = Channel.CreateUnbounded<string>();
        Task program = new GateLight(_line.Address, NewToken(), Gate, async (id, cancellation) =>
        {
            acted.Writer.TryWrite(id);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }).RunAsync(CancellationToken.None);
        await StreamsAsync(1, program);

        // Each holds the next one up for ten seconds, so the turn of the last comes when it is no news any more: whether the refusal takes
        // one second or fifty, only a program that works off its queue afterwards acts on it.
        BoxEvent last = null!;
        for (int car = 1; car <= 8; car++)
        {
            last = Comes($"car {car}");
        }

        await ReadAsync(last);

        AccessTokens tokens = _app.Services.GetRequiredService<AccessTokens>();
        Assert.NotNull(tokens.Revoke(Assert.Single(tokens.List()).Id));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => program.WaitAsync(Patient));
        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
        Assert.True(acted.Writer.TryComplete());
        Assert.DoesNotContain(last.Id, await acted.Reader.ReadAllAsync().ToListAsync());
    }

    [Fact]
    public async Task The_documented_example_says_that_it_was_refused_also_when_its_work_fails_on_being_cancelled()
    {
        bool failed = false;
        Channel<string> acted = Channel.CreateUnbounded<string>();
        Task program = new GateLight(_line.Address, NewToken(), Gate, async (id, cancellation) =>
        {
            long began = Stopwatch.GetTimestamp();
            await using CancellationTokenRegistration onCancel = cancellation.Register(() =>
            {
                // Only when the program ends: at its time limit of ten seconds this would throw on a timer, where nobody can catch it.
                if (Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(9))
                {
                    failed = true;
                    throw new IOException("The light cannot be let go of.");
                }
            });
            acted.Writer.TryWrite(id);
            await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
        }).RunAsync(CancellationToken.None);
        await StreamsAsync(1, program);

        // The refusal comes some seconds after the token's end, and one of these is being worked on then.
        for (int car = 1; car <= 5; car++)
        {
            _ = Comes($"car {car}");
        }

        _ = await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient);
        AccessTokens tokens = _app.Services.GetRequiredService<AccessTokens>();
        Assert.NotNull(tokens.Revoke(Assert.Single(tokens.List()).Id));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => program.WaitAsync(Patient));
        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
        Assert.True(failed, "Nothing was being worked on when the program ended.");
    }

    /// <summary>What no waiting mends: a name the server does not go by, a way round its proxy, an address that is not there.</summary>
    [Theory]
    [InlineData("400 Bad Request")]
    [InlineData("403 Forbidden")]
    [InlineData("404 Not Found")]
    public async Task The_documented_example_ends_when_it_is_not_let_in_and_does_not_blame_its_token(string status)
    {
        _line.Answer(status);

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new GateLight(_line.Address, NewToken(), Gate, (_, _) => Task.CompletedTask).RunAsync(CancellationToken.None).WaitAsync(Patient));

        Assert.Contains(status[..3], refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("refuses the token", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_documented_example_goes_on_from_now_when_its_cursor_is_gone()
    {
        Channel<string> acted = Channel.CreateUnbounded<string>();
        using var stop = new CancellationTokenSource();
        Task program = new GateLight(_line.Address, NewToken(), Gate, async (id, cancellation) => await acted.Writer.WriteAsync(id, cancellation)).RunAsync(stop.Token);
        await StreamsAsync(1, program);

        // Once it has acted it has a cursor.
        BoxEvent first = Comes("the first car");
        Assert.Equal(first.Id, await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient));
        _line.Cut();
        await StreamsAsync(0, program);

        // As after a copy that was put back: the server's journal is another one.
        _app.Services.GetRequiredService<EventStore>().BecomeAnotherJournal(0);
        _line.Mend();
        await StreamsAsync(1, program);
        BoxEvent next = Comes("the next car");

        Assert.Equal(next.Id, await acted.Reader.ReadAsync().AsTask().WaitAsync(Patient));
        Assert.Equal([false, true, false], _line.Asked.Select(asked => asked.StartsWith("GET /api/integration/v1/events/stream?after=", StringComparison.Ordinal)));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => program);
    }

    [Fact]
    public async Task The_documented_example_waits_as_long_as_it_is_told_to()
    {
        // Far longer than it waits of itself. A slow machine only makes it longer.
        _line.Answer("429 Too Many Requests", "Retry-After: 12");
        using var stop = new CancellationTokenSource();
        Task program = new GateLight(_line.Address, NewToken(), Gate, (_, _) => Task.CompletedTask).RunAsync(stop.Token);

        await StreamsAsync(1, program);

        Assert.Equal(2, _line.Asked.Count);
        Assert.True(_line.BetweenTheLastTwo > TimeSpan.FromSeconds(11.5), "It asked again before it was to.");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => program);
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
    private BoxEvent Comes(string car, string camera = Gate, string source = AnalysisSources.ServerAnalytics, DateTimeOffset? start = null) =>
        Events.Ensure(source, CameraEventKinds.Vehicle, camera, car, EventSeverity.Info, "Seen", start);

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

    /// <summary>
    /// Waits until the program has read the event and everything before it. It answers a ping only when it has read that far, and the server
    /// sends the next one only after the answer: of two answers after the event came, the second is to a ping that came behind it.
    /// </summary>
    private async Task ReadAsync(BoxEvent e)
    {
        await UntilAsync(() => _line.Told.Contains(e.Id, StringComparison.Ordinal));
        int answers = _line.Answers;
        await UntilAsync(() => _line.Answers >= answers + 2);

        static async Task UntilAsync(Func<bool> condition)
        {
            using var patience = new CancellationTokenSource(Patient);
            while (!condition())
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
            }
        }
    }

    /// <summary>The network between the program and the server. While it is cut, whoever connects is hung up on.</summary>
    private sealed class Line : IDisposable
    {
        /// <summary>The first byte of a pong on the line.</summary>
        private const byte Pong = 0x8A;

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _ends = [];
        private readonly Lock _gate = new();
        private readonly List<string> _asked = [];
        private readonly StringBuilder _told = new();
        private readonly int _server;
        private long _askedAt;
        private bool _cut;
        private string? _answer;

        public Line(int server)
        {
            _server = server;
            _listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            _ = AcceptAsync();
        }

        public Uri Address { get; }

        /// <summary>The beginning of each request that was made over the line.</summary>
        public IReadOnlyList<string> Asked
        {
            get
            {
                lock (_gate)
                {
                    return [.. _asked];
                }
            }
        }

        /// <summary>How long after the request before it the last one was made.</summary>
        public TimeSpan BetweenTheLastTwo { get; private set; }

        /// <summary>How many of the server's pings the program has answered.</summary>
        public int Answers { get; private set; }

        /// <summary>All that came back over the line. The server sends its messages as they are, so an event's id can be read in it.</summary>
        public string Told
        {
            get
            {
                lock (_gate)
                {
                    return _told.ToString();
                }
            }
        }

        /// <summary>The next request is given this answer, and the server never hears of it.</summary>
        public void Answer(string status, string header = "X-Test: 1")
        {
            lock (_gate)
            {
                _answer = $"HTTP/1.1 {status}\r\n{header}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            }
        }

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
                await Task.WhenAny(AskAsync(near.GetStream(), far.GetStream()), TellAsync(far.GetStream(), near.GetStream()));
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // Cut, or one side hung up.
            }
        }

        // A connection may carry several requests: one that was refused leaves it open.
        private async Task AskAsync(NetworkStream from, NetworkStream to)
        {
            byte[] part = new byte[4096];
            while (await from.ReadAsync(part) is var length and > 0)
            {
                string text = Encoding.Latin1.GetString(part, 0, length);
                string? answer = null;
                lock (_gate)
                {
                    if (text.StartsWith("GET /", StringComparison.Ordinal))
                    {
                        _asked.Add(text);
                        (answer, _answer) = (_answer, null);
                        BetweenTheLastTwo = Stopwatch.GetElapsedTime(_askedAt);
                        _askedAt = Stopwatch.GetTimestamp();
                    }
                    else if (part[0] == Pong && (part[1] & 0x7F) > 0)
                    {
                        // An answer repeats what the ping held. The program also sends empty ones of itself, and they say nothing.
                        Answers++;
                    }
                }

                if (answer is not null)
                {
                    await from.WriteAsync(Encoding.ASCII.GetBytes(answer));
                    return;
                }

                await to.WriteAsync(part.AsMemory(0, length));
            }
        }

        private async Task TellAsync(NetworkStream from, NetworkStream to)
        {
            byte[] part = new byte[4096];
            while (await from.ReadAsync(part) is var length and > 0)
            {
                await to.WriteAsync(part.AsMemory(0, length));
                lock (_gate)
                {
                    _told.Append(Encoding.Latin1.GetString(part, 0, length));
                }
            }
        }
    }
}
