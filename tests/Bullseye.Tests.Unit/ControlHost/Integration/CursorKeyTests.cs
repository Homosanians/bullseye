using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.ControlHost.Integration.IntegrationWorld;

namespace Bullseye.Tests.Unit.ControlHost.Integration;

/// <summary>What becomes of the events when the key of the cursors is damaged or cannot be had: a cursor is lost at most, and never the events.</summary>
public sealed class CursorKeyTests : IDisposable
{
    private static readonly string[] Lists = ["events", "events?after=x"];

    private readonly TempDirectory _directory = new();
    private readonly CapturedLogs _logs = new();
    private string? _token;

    private string KeyPath => Path.Combine(ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true).Keys, EventCursors.KeyFileName);

    public void Dispose()
    {
        _logs.Dispose();
        _directory.Dispose();
    }

    /// <summary>One run of the server over the same data as the one before.</summary>
    private async Task RunAsync(Func<HttpClient, WebApplication, Task> during)
    {
        await using WebApplication app = ControlApp.Build(
            ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true),
            builder =>
            {
                ControlHostFixture.UseTestServerWithoutNetwork(builder);
                builder.Logging.AddProvider(_logs);
            },
            TextWriter.Null);
        await app.StartAsync();
        if (_token is null)
        {
            UserRecord admin = app.Services.GetRequiredService<AccountStore>().ListUsers()[0];
            _token = app.Services.GetRequiredService<AccessTokens>().Create("Program", TokenRights.Read, null, null, admin.Id, admin.Name, out _)!.Value.Key;
        }

        using HttpClient program = app.GetTestClient();
        program.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        await during(program, app);
        await app.StopAsync();
    }

    private async Task<string> CursorOfAGoodRunAsync()
    {
        string cursor = string.Empty;
        await RunAsync(async (program, _) => cursor = CursorOf(await OkAsync(program, "events")));
        return cursor;
    }

    /// <summary>The list is read, the old cursor is gone, and the ones given now are good.</summary>
    private static async Task OnlyTheOldCursorIsLostAsync(HttpClient program, string old)
    {
        string fresh = CursorOf(await OkAsync(program, "events"));
        (HttpStatusCode status, JsonElement problem) = await GetAsync(program, $"events?after={old}");
        Assert.Equal((HttpStatusCode.Gone, Problems.CursorGone), (status, problem.GetProperty("type").GetString()));
        foreach (string cursor in new[] { fresh, CursorOf(problem) })
        {
            await OkAsync(program, $"events?after={cursor}");
        }
    }

    private IEnumerable<CapturedLogs.Line> AboutTheKey => _logs.Lines.Where(line => line.Message.Contains(EventCursors.KeyFileName, StringComparison.Ordinal));

    [Fact]
    public async Task A_key_file_of_the_wrong_length_costs_the_old_cursors_and_stays_beside_the_new_one()
    {
        string old = await CursorOfAGoodRunAsync();
        byte[] cut = File.ReadAllBytes(KeyPath)[..^1];
        File.WriteAllBytes(KeyPath, cut);

        string fresh = string.Empty;
        await RunAsync(async (program, _) =>
        {
            await OnlyTheOldCursorIsLostAsync(program, old);
            fresh = CursorOf(await OkAsync(program, "events"));
        });

        string aside = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(KeyPath)!, EventCursors.KeyFileName + ".unusable-*"));
        Assert.Equal(cut, File.ReadAllBytes(aside));
        CapturedLogs.Line said = Assert.Single(AboutTheKey);
        Assert.Equal(LogLevel.Error, said.Level);
        Assert.Contains(aside, said.Message, StringComparison.Ordinal);

        // The new key was kept: a cursor is good over the next start again.
        await RunAsync(async (program, _) => await OkAsync(program, $"events?after={fresh}"));
        Assert.Single(AboutTheKey);
    }

    [Theory]
    [InlineData("cannot be read")]
    [InlineData("cannot be made")]
    public async Task A_key_file_that_cannot_be_had_is_told_of_once_and_the_cursors_are_good_for_the_run(string why)
    {
        string old = await CursorOfAGoodRunAsync();
        byte[] key = File.ReadAllBytes(KeyPath);
        FileStream? held = null;
        if (why == "cannot be read")
        {
            held = new FileStream(KeyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        else
        {
            File.Delete(KeyPath);
            Directory.CreateDirectory(KeyPath);
        }

        using (held)
        {
            await RunAsync(async (program, _) =>
            {
                await OnlyTheOldCursorIsLostAsync(program, old);
                await OnlyTheOldCursorIsLostAsync(program, old);
            });
        }

        CapturedLogs.Line said = Assert.Single(AboutTheKey);
        Assert.Equal(LogLevel.Error, said.Level);
        Assert.Contains(KeyPath, said.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(KeyPath)!, EventCursors.KeyFileName + ".unusable-*"));

        // A key that could not be read is still there, and with it the cursors that were given under it.
        if (why == "cannot be read")
        {
            Assert.Equal(key, File.ReadAllBytes(KeyPath));
            await RunAsync(async (program, _) => await OkAsync(program, $"events?after={old}"));
        }
    }

    [Fact]
    public async Task A_damaged_key_does_not_take_the_place_of_what_is_said_while_the_logs_are_refused()
    {
        LogDatabaseGateTests.SeedNewer(Path.Combine(_directory.Path, LogDatabase.FileName));
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        File.WriteAllBytes(KeyPath, [1, 2, 3]);

        await RunAsync(async (program, app) =>
        {
            foreach (string path in Lists)
            {
                (HttpStatusCode status, JsonElement problem) = await GetAsync(program, path);
                Assert.Equal((path, HttpStatusCode.ServiceUnavailable, Problems.LogsOff), (path, status, problem.GetProperty("type").GetString()));
            }

            (HttpStatusCode stream, _, string refused) = await ProgramStream.RefusedAsync(app.GetTestServer(), _token!);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, stream);
            Assert.Contains(Problems.LogsOff, refused, StringComparison.Ordinal);
        });
    }
}
