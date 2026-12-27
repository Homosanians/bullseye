using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>What the composition root does before it listens: the first admin, the database, the keys.</summary>
public class ControlStartTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private static WebApplication Build(ControlOptions options, CapturedLogs logs) =>
        ControlApp.Build(options, builder => ControlHostFixture.Configure(builder, new ManualTimeProvider(Start), logs));

    [Theory]
    [InlineData("admin", "short-pw")]
    [InlineData("", "a-long-enough-password")]
    [InlineData("bad\u0007name", "a-long-enough-password")]
    public void A_first_admin_password_that_cannot_be_used_stops_the_start_and_is_not_logged(string user, string password)
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true) with { AdminUser = user, AdminPassword = password };

        ControlStartException refused = Assert.Throws<ControlStartException>(() => Build(options, logs));

        Assert.NotEmpty(refused.Problems);
        Assert.Contains("BULLSEYE_ADMIN_", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(password, logs.Text + refused.Message, StringComparison.Ordinal);
        Assert.Contains(logs.Lines, line => line.Level >= LogLevel.Error);

        // The database was let go: the next start can open it, and no account was made.
        using ControlDatabase database = ControlDatabase.Open(Path.Combine(directory.Path, ControlDatabase.FileName));
        using var meter = new System.Diagnostics.Metrics.Meter("test");
        Assert.False(new AccountStore(database, TimeProvider.System, meter, ControlHostFixture.CheapIterations).AnyUser());
    }

    [Fact]
    public async Task A_start_with_the_password_still_set_after_the_account_exists_warns_and_changes_nothing()
    {
        using var directory = new TempDirectory();
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true);
        var first = new CapturedLogs();
        await (await Started(options, first)).DisposeAsync();
        Assert.Contains(first.Lines, line => line.Message.Contains("first admin", StringComparison.OrdinalIgnoreCase));

        var second = new CapturedLogs();
        await using WebApplication again = await Started(options with { AdminPassword = "another-long-password" }, second);

        Assert.Single(second.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains(FirstAdminFromEnvironment.PasswordVariable, StringComparison.Ordinal));
        Assert.DoesNotContain("another-long-password", second.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(ControlHostFixture.AdminPassword, first.Text + second.Text, StringComparison.Ordinal);
        Assert.NotNull(again.Services.GetRequiredService<AccountStore>().Verify(ControlHostFixture.AdminUser, ControlHostFixture.AdminPassword));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stop_that_takes_longer_than_its_time_is_said_and_ends_with_a_code_not_with_a_crash(bool anotherFails)
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), builder =>
        {
            ControlHostFixture.Configure(builder, new ManualTimeProvider(Start), logs);
            builder.Services.AddSingleton<IHostedService>(new StopsBadly(async token =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }));
            if (anotherFails)
            {
                builder.Services.AddSingleton<IHostedService>(new StopsBadly(_ => throw new InvalidOperationException("its stop failed")));
            }

            builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromMilliseconds(200));
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        Task<int> run = ControlApp.RunAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        app.Lifetime.StopApplication();
        int code = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, code);
        Assert.Single(logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("did not stop in order", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stop_out_of_order_names_the_parts_that_took_long_the_longest_first()
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        var time = new ManualTimeProvider(Start);
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), builder =>
        {
            ControlHostFixture.Configure(builder, time, logs);
            builder.Services.AddSingleton<IHostedService>(new StopsBadly(_ => throw new InvalidOperationException("would not stop")));
            builder.Services.AddSingleton<IHostedService>(services => new NeedsLogs<TakesItsTime>(
                services.GetRequiredService<LogDatabase>(), () => new TakesItsTime(time, TimeSpan.FromSeconds(3.5))));
            builder.Services.AddSingleton<IHostedService>(services => new NeedsLogs<RunsAnother>(
                services.GetRequiredService<LogDatabase>(), () => new RunsAnother(new HeldInside(time), time)));
            builder.Services.AddSingleton<IServer>(new SlowServer(time, TimeSpan.FromSeconds(1.2)));
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        app.Lifetime.ApplicationStopping.Register(() => time.Advance(TimeSpan.FromSeconds(0.5)));
        Task<int> run = ControlApp.RunAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        app.Lifetime.StopApplication();

        Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(30)));
        string said = Assert.Single(logs.Lines, line => line.Message.Contains("did not stop in order", StringComparison.Ordinal)).Message;
        Assert.EndsWith("Longest: TakesItsTime 3.5 s, HeldInside 2.0 s, web server 1.2 s, stop callbacks 0.5 s", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stop_that_ran_out_of_time_is_said_though_no_part_failed()
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        var time = new ManualTimeProvider(Start);
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), builder =>
        {
            ControlHostFixture.Configure(builder, time, logs);
            builder.Services.AddSingleton<IServer>(new SlowServer(time, ControlApp.ShutdownTimeout));
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        Task<int> run = ControlApp.RunAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        app.Lifetime.StopApplication();

        Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(30)));
        string said = Assert.Single(logs.Lines, line => line.Message.Contains("did not stop in order", StringComparison.Ordinal)).Message;
        Assert.EndsWith("Longest: web server 5.0 s", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_time_a_part_still_took_to_start_is_not_counted_as_a_part_that_stopped()
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        var time = new ManualTimeProvider(Start);
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), builder =>
        {
            ControlHostFixture.Configure(builder, time, logs);
            builder.Services.AddSingleton<IHostedService>(new StopsBadly(_ => throw new InvalidOperationException("would not stop")));
            builder.Services.AddSingleton<IHostedService>(services => new StartsOnAfterTheStop(services.GetRequiredService<IHostApplicationLifetime>(), time));
        });

        Assert.Equal(1, await ControlApp.RunAsync(app).WaitAsync(TimeSpan.FromSeconds(30)));
        string said = Assert.Single(logs.Lines, line => line.Message.Contains("did not stop in order", StringComparison.Ordinal)).Message;
        Assert.EndsWith("Longest: no part took long", said, StringComparison.Ordinal);
    }

    /// <summary>Told to stop while it starts, it takes its time to end the start.</summary>
    private sealed class StartsOnAfterTheStop(IHostApplicationLifetime lifetime, ManualTimeProvider time) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lifetime.StopApplication();
            time.Advance(TimeSpan.FromSeconds(8));
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void Every_hosted_service_that_runs_others_says_how_long_each_took_to_stop()
    {
        Type[] silent = [.. typeof(ControlApp).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IHostedService)) && !type.IsAssignableTo(typeof(IStopsInParts)))
            .Where(type => type.GetConstructors().SelectMany(constructor => constructor.GetParameters()).Count(parameter => parameter.ParameterType.IsAssignableTo(typeof(IHostedService))) > 1)];

        Assert.True(silent.Length == 0, "Stops others without their times: " + string.Join(", ", silent.Select(type => type.Name)));
    }

    private sealed class HeldInside(ManualTimeProvider time) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            return Task.CompletedTask;
        }
    }

    private sealed class RunsAnother(IHostedService other, TimeProvider time) : IHostedService, IStopsInParts
    {
        private readonly PartsInTurn _parts = new(time);

        IReadOnlyList<(string Name, TimeSpan Took)> IStopsInParts.Stopped => _parts.Stopped;

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => _parts.StopAsync([other], cancellationToken);
    }

    private sealed class TakesItsTime(ManualTimeProvider time, TimeSpan stop) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            time.Advance(stop);
            return Task.CompletedTask;
        }
    }

    /// <summary>A web server that serves nothing and takes its time to stop, as one with a request still open does.</summary>
    private sealed class SlowServer(ManualTimeProvider time, TimeSpan stop) : IServer
    {
        public IFeatureCollection Features { get; } = new FeatureCollection();

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken)
            where TContext : notnull => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            time.Advance(stop);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task A_stop_in_order_ends_with_zero()
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        await using WebApplication app = Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), logs);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());

        Task<int> run = ControlApp.RunAsync(app);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        app.Lifetime.StopApplication();

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.DoesNotContain(logs.Lines, line => line.Message.Contains("did not stop in order", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stop_while_the_host_still_starts_is_a_stop_in_order_of_what_had_started()
    {
        using var directory = new TempDirectory();
        var logs = new CapturedLogs();
        bool stopped = false;
        await using WebApplication app = ControlApp.Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true), builder =>
        {
            ControlHostFixture.Configure(builder, new ManualTimeProvider(Start), logs);
            builder.Services.AddSingleton<IHostedService>(new StopsBadly(_ =>
            {
                stopped = true;
                return Task.CompletedTask;
            }));
            builder.Services.AddHostedService<StopsAtTheStart>();
        });

        Assert.Equal(0, await ControlApp.RunAsync(app).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(stopped, "what had started was not told to stop");
    }

    /// <summary>The stop comes, as an early SIGTERM does, while this part is still busy starting.</summary>
    private sealed class StopsAtTheStart(IHostApplicationLifetime lifetime) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lifetime.StopApplication();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StopsBadly(Func<CancellationToken, Task> stop) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => stop(cancellationToken);
    }

    [Fact]
    public async Task A_second_host_on_the_same_data_directory_is_refused_with_a_clear_message()
    {
        using var directory = new TempDirectory();
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true);
        await using WebApplication running = await Started(options, new CapturedLogs());
        var logs = new CapturedLogs();

        ControlStartException refused = Assert.Throws<ControlStartException>(() => Build(options, logs));

        Assert.Contains("already open", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(logs.Lines, line => line.Level == LogLevel.Critical);
    }

    [Fact]
    public void A_database_written_by_something_else_is_refused_and_left_as_it_is()
    {
        using var directory = new TempDirectory();
        string file = Path.Combine(directory.Path, ControlDatabase.FileName);
        File.WriteAllText(file, "this is not a database at all, and it is long enough to be looked at");

        ControlStartException refused = Assert.Throws<ControlStartException>(() => Build(ControlHostFixture.OptionsFor(directory.Path, withAdmin: false), new CapturedLogs()));

        Assert.Contains(file, refused.Message, StringComparison.Ordinal);
        Assert.Equal("this is not a database at all, and it is long enough to be looked at", File.ReadAllText(file));
    }

    [Fact]
    public void A_key_file_of_the_wrong_length_stops_the_start_and_is_left_as_it_is()
    {
        using var directory = new TempDirectory();
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: false);
        string key = Path.Combine(options.Keys, ControlApp.CameraKeyFileName);
        Directory.CreateDirectory(options.Keys);
        File.WriteAllBytes(key, [1, 2, 3, 4, 5]);
        var logs = new CapturedLogs();

        ControlStartException refused = Assert.Throws<ControlStartException>(() => Build(options, logs));

        Assert.Contains(key, refused.Message, StringComparison.Ordinal);
        Assert.Contains("5 bytes", refused.Message, StringComparison.Ordinal);
        Assert.Contains(logs.Lines, line => line.Level == LogLevel.Critical);
        Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(key));
    }

    [Fact]
    public async Task The_data_and_key_directories_are_made_and_the_key_is_kept_outside_the_database()
    {
        using var directory = new TempDirectory();
        string data = Path.Combine(directory.Path, "data");
        ControlOptions options = ControlHostFixture.OptionsFor(data, withAdmin: false) with { KeyDirectory = Path.Combine(directory.Path, "keys") };

        await using WebApplication app = await Started(options, new CapturedLogs());

        Assert.True(File.Exists(Path.Combine(data, ControlDatabase.FileName)));
        Assert.Equal(32, new FileInfo(Path.Combine(directory.Path, "keys", ControlApp.CameraKeyFileName)).Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(data));
        }
    }

    [Fact]
    public async Task Every_store_shares_the_one_meter_and_the_one_clock_of_the_host()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        System.Diagnostics.Metrics.Meter meter = host.Services.GetRequiredService<System.Diagnostics.Metrics.Meter>();
        using var measured = new MeterReadings(meter);

        await host.SignInAsync();

        Assert.Equal(ControlApp.MeterName, meter.Name);
        Assert.Equal(1, measured.Sum("bullseye.control.sign_in.attempts", "outcome", "signed_in"));
        Assert.Equal(1, measured.Sum("bullseye.control.sessions.opened"));
        Assert.Same(host.Time, host.Services.GetRequiredService<TimeProvider>());
        Assert.Same(host.Services.GetRequiredService<CameraStore>(), host.Services.GetRequiredService<CameraStore>());
        Assert.NotNull(host.Services.GetRequiredService<SettingsStore>().Snapshot());
    }

    private static async Task<WebApplication> Started(ControlOptions options, CapturedLogs logs)
    {
        WebApplication app = Build(options, logs);
        await app.StartAsync();
        return app;
    }
}
