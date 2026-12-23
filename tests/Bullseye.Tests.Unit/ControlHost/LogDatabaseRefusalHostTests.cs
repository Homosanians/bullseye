using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The composition root as production builds it, over a <c>logs.sqlite</c> it must refuse: the host starts and stays up, says why in
/// health, and leaves the file as it found it.
/// </summary>
public sealed class LogDatabaseRefusalHostTests
{
    [Fact]
    public async Task A_newer_logs_database_leaves_the_host_up_says_why_in_health_and_keeps_every_byte()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase first = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance))
        {
            first.Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE meta SET value = '99' WHERE key = 'schema_version';";
                return command.ExecuteNonQuery();
            });
        }

        byte[] before = File.ReadAllBytes(path);
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true);
        await using (WebApplication app = ControlApp.Build(options, ControlHostFixture.UseTestServerWithoutNetwork, TextWriter.Null))
        {
            await app.StartAsync();
            IHostApplicationLifetime lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
            // A browser: the session's cookie goes with the next request.
            using HttpClient client = new(new CookieContainerHandler(new CookieContainer()) { InnerHandler = app.GetTestServer().CreateHandler() })
            {
                BaseAddress = new Uri("http://bullseye.test/"),
            };

            // The background services run on their own tasks: one that fails at its start stops the host within this time.
            await Task.Delay(TimeSpan.FromSeconds(3));

            using HttpResponseMessage signedIn = await client.PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword });
            Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
            using HttpResponseMessage ready = await client.GetAsync("api/v1/health/ready");
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            using JsonDocument health = JsonDocument.Parse(await client.GetStringAsync("api/v1/health"));
            JsonElement alert = Assert.Single(health.RootElement.GetProperty("alerts").EnumerateArray(), each => each.GetProperty("kind").GetString() == AlertKinds.LogsDatabaseRefused);
            Assert.Equal("error", alert.GetProperty("severity").GetString());
            Assert.Contains("schema version 99", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain(directory.Path, alert.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
            Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        // Nothing set aside, copied or left beside it: the file and its lock only.
        Assert.Equal(
            [LogDatabase.FileName, LogDatabase.FileName + ".lock"],
            Directory.GetFiles(directory.Path).Select(Path.GetFileName).Where(name => name!.StartsWith(LogDatabase.FileName, StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task With_the_logs_refused_the_host_stays_up_past_a_day_of_every_sweep()
    {
        // Review of PR 571: a sweep that reached the refused logs at its first tick (scenes every 10 minutes, faces hourly) stopped the
        // host. The production root, every hosted service in it, on a clock the test moves past a day.
        // On a pool thread and bounded: a loop that never waits on the clock spins inside Advance, and must fail the test, not hang the run.
        // The bound is for that spin, not for speed: the CI runner, busy with the other tests, took more than 2 minutes for the day.
        await Task.Run(PastADayAsync).WaitAsync(TimeSpan.FromMinutes(10));
    }

    private static async Task PastADayAsync()
    {
        using var directory = new TempDirectory();
        LogDatabaseGateTests.SeedNewer(Path.Combine(directory.Path, LogDatabase.FileName));
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true);
        await using WebApplication app = ControlApp.Build(options, builder =>
        {
            ControlHostFixture.UseTestServerWithoutNetwork(builder);
            builder.Services.RemoveAll<TimeProvider>();
            builder.Services.AddSingleton<TimeProvider>(time);
        }, TextWriter.Null);
        await app.StartAsync();
        IHostApplicationLifetime lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        Assert.NotNull(app.Services.GetRequiredService<LogDatabase>().Problem);

        for (int step = 0; step < 26 * 12 && !lifetime.ApplicationStopping.IsCancellationRequested; step++)
        {
            time.Advance(TimeSpan.FromMinutes(5));

            // The loops woken by the clock run on their own tasks: give them the time to fail, if they would.
            await Task.Delay(5);
        }

        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }
}
