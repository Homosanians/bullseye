using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The first-run setup needs the one-time code the box prints to its log at start: whoever reaches a new box
/// before its owner cannot make the first admin without it.
/// </summary>
public partial class SetupCodeTests
{
    private const string Refused = "urn:bullseye:problem:setup-code-refused";
    private const string Password = "a-long-enough-password";

    [GeneratedRegex("^[2-9A-HJKMNP-Z]{4}-[2-9A-HJKMNP-Z]{4}-[2-9A-HJKMNP-Z]{4}$")]
    private static partial Regex MadeCode();

    private static Task<HttpResponseMessage> SetUp(HttpClient client, object body) => client.PostAsJsonAsync("api/v1/setup", body);

    private static async Task<(HttpStatusCode Status, string Text, JsonElement Body)> ReadAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    /// <summary>A box without an admin and without a preset code: it makes its own and prints it.</summary>
    private static Task<ControlHostFixture> StartWithMadeCodeAsync() =>
        ControlHostFixture.StartAsync(withAdmin: false, options: options => options with { SetupCode = null });

    /// <summary>The code the start printed: the value of the one line that carries it.</summary>
    private static string PrintedCode(ControlHostFixture host)
    {
        CapturedLogs.Line line = Assert.Single(host.Logs.Lines, line => line.Message.Contains("First-run setup code", StringComparison.Ordinal));
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, line.Level);
        string value = Assert.Single(line.Values, value => value.StartsWith("Code=", StringComparison.Ordinal));
        return value["Code=".Length..];
    }

    [Fact]
    public async Task Setup_without_the_code_is_refused_and_makes_nobody()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);

        (HttpStatusCode status, _, JsonElement body) = await ReadAsync(await SetUp(host.Client, new { username = "owner", password = Password }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(Refused, body.GetProperty("type").GetString());
        Assert.Contains("docker logs", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal("setupCode", Assert.Single(body.GetProperty("errors").EnumerateArray()).GetProperty("path").GetString());
        Assert.False(host.Services.GetRequiredService<AccountStore>().AnyUser());
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("setup code was missing or wrong", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wrong_code_is_refused_and_wrong_codes_are_throttled_like_passwords()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        HttpClient guesser = host.NewBrowser(IPAddress.Parse("192.0.2.66"));

        for (int attempt = 1; attempt <= SignInThrottle.PairFailuresBeforeDelay; attempt++)
        {
            (HttpStatusCode wrong, string text, JsonElement body) = await ReadAsync(await SetUp(guesser, new { username = "intruder", password = Password, setupCode = $"WRONG-CODE-{attempt}" }));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong);
            Assert.Equal(Refused, body.GetProperty("type").GetString());
            Assert.DoesNotContain("WRONG-CODE", text, StringComparison.Ordinal);
        }

        // Past the free failures the source waits, and not even the right code is looked at meanwhile.
        using HttpResponseMessage turnedAway = await SetUp(guesser, new { username = "intruder", password = Password, setupCode = ControlHostFixture.SetupCode });
        (HttpStatusCode status, _, JsonElement problem) = await ReadAsync(turnedAway);
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal("urn:bullseye:problem:too-many-attempts", problem.GetProperty("type").GetString());
        Assert.Equal("30", turnedAway.Headers.RetryAfter?.ToString());
        Assert.False(host.Services.GetRequiredService<AccountStore>().AnyUser());

        // Another source is not held up by the guesser.
        Assert.Equal(HttpStatusCode.OK, (await SetUp(host.Client, new { username = "owner", password = Password, setupCode = ControlHostFixture.SetupCode })).StatusCode);
    }

    [Fact]
    public async Task The_wait_ends_and_the_right_code_then_works()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        for (int attempt = 0; attempt < SignInThrottle.PairFailuresBeforeDelay; attempt++)
        {
            await SetUp(host.Client, new { username = "owner", password = Password, setupCode = "not-the-code" });
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SetUp(host.Client, new { username = "owner", password = Password, setupCode = ControlHostFixture.SetupCode })).StatusCode);
        host.Time.Advance(SignInThrottle.FirstDelay + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, (await SetUp(host.Client, new { username = "owner", password = Password, setupCode = ControlHostFixture.SetupCode })).StatusCode);
    }

    [Fact]
    public async Task The_right_code_works_once_and_is_gone_with_the_first_admin()
    {
        await using ControlHostFixture host = await StartWithMadeCodeAsync();
        string code = PrintedCode(host);
        Assert.Matches(MadeCode(), code);

        // Case, spaces and dashes do not matter: the code is read off a log and typed.
        string typed = code.Replace("-", " ", StringComparison.Ordinal).ToLowerInvariant();
        using HttpResponseMessage made = await SetUp(host.Client, new { username = "owner", password = Password, setupCode = typed });
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);

        SetupCode held = host.Services.GetRequiredService<SetupCode>();
        Assert.False(held.Required);
        Assert.False(held.Matches(code));
        (HttpStatusCode again, _, JsonElement body) = await ReadAsync(await SetUp(host.NewBrowser(), new { username = "second", password = Password, setupCode = code }));
        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Equal("urn:bullseye:problem:setup-done", body.GetProperty("type").GetString());
    }

    [Fact]
    public async Task The_code_is_in_no_answer_no_stored_file_and_no_log_line_but_the_start_line()
    {
        await using ControlHostFixture host = await StartWithMadeCodeAsync();
        string code = PrintedCode(host);
        string bare = code.Replace("-", string.Empty, StringComparison.Ordinal);
        var answers = new StringBuilder();

        async Task Keep(HttpResponseMessage response)
        {
            answers.Append(response.Headers).Append(await response.Content.ReadAsStringAsync());
        }

        await Keep(await host.Client.GetAsync("api/v1/session"));
        await Keep(await SetUp(host.Client, new { username = "owner", password = Password }));
        await Keep(await SetUp(host.Client, new { username = "owner", password = Password, setupCode = "WXYZ-WXYZ-WXYZ" }));
        await Keep(await SetUp(host.Client, new { username = "owner", password = "short", setupCode = code }));
        await Keep(await SetUp(host.Client, new { username = "owner", password = Password, setupCode = code }));
        await Keep(await host.Client.GetAsync("api/v1/session"));
        await host.StopAsync();

        Assert.DoesNotContain(bare, answers.ToString().Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        CapturedLogs.Line printed = Assert.Single(host.Logs.Lines, line => line.ToString().Contains(code, StringComparison.Ordinal) || line.ToString().Contains(bare, StringComparison.Ordinal));
        Assert.Contains("First-run setup code", printed.Message, StringComparison.Ordinal);
        // Every stored file but the databases' locks, which the host holds alone and which hold nothing.
        foreach (string file in Directory.EnumerateFiles(host.DataDirectory, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".lock", StringComparison.Ordinal)))
        {
            // The databases stay open in the host; they are read beside it.
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            byte[] bytes = copy.ToArray();
            string asText = Encoding.UTF8.GetString(bytes) + Encoding.Unicode.GetString(bytes);
            Assert.DoesNotContain(bare, asText, StringComparison.Ordinal);
            Assert.DoesNotContain(code, asText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Each_start_makes_a_new_code()
    {
        await using ControlHostFixture first = await StartWithMadeCodeAsync();
        await using ControlHostFixture second = await StartWithMadeCodeAsync();

        Assert.NotEqual(PrintedCode(first), PrintedCode(second));
    }

    [Fact]
    public async Task The_setup_lines_name_Bullseye_not_the_box()
    {
        await using ControlHostFixture made = await StartWithMadeCodeAsync();
        await using ControlHostFixture preset = await ControlHostFixture.StartAsync(withAdmin: false, options: options => options with { SetupCode = "preset-code-4f9e" });

        CapturedLogs.Line printed = Assert.Single(made.Logs.Lines, line => line.Message.Contains("First-run setup code", StringComparison.Ordinal));
        CapturedLogs.Line named = Assert.Single(preset.Logs.Lines, line => line.Message.Contains(SetupCode.Variable, StringComparison.Ordinal));
        foreach (CapturedLogs.Line line in new[] { printed, named })
        {
            Assert.StartsWith("Bullseye has no account yet.", line.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("box", line.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task A_preset_code_is_the_code_and_is_not_printed()
    {
        const string Preset = "preset-code-4f9e";
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false, options: options => options with { SetupCode = Preset });

        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("First-run setup code", StringComparison.Ordinal));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains(SetupCode.Variable, StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetUp(host.Client, new { username = "owner", password = Password, setupCode = "preset-code-0000" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetUp(host.Client, new { username = "owner", password = Password, setupCode = Preset })).StatusCode);
        Assert.DoesNotContain("4f9e", host.Logs.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_short_preset_is_used_with_a_warning_that_does_not_print_it()
    {
        const string Preset = "weak-7c1d";
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false, options: options => options with { SetupCode = Preset });

        CapturedLogs.Line warning = Assert.Single(host.Logs.Lines, line => line.Message.Contains("easier to guess", StringComparison.Ordinal));
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, warning.Level);
        Assert.Equal(HttpStatusCode.OK, (await SetUp(host.Client, new { username = "owner", password = Password, setupCode = Preset })).StatusCode);
        Assert.DoesNotContain("7c1d", host.Logs.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_preset_as_long_as_a_made_code_gets_no_warning()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false, options: options => options with { SetupCode = "abcd-efgh-jkmn" });

        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("easier to guess", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_box_whose_admin_came_from_the_environment_prints_no_code()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => options with { SetupCode = null });

        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("setup code", StringComparison.OrdinalIgnoreCase));
        Assert.False(host.Services.GetRequiredService<SetupCode>().Required);
    }

    [Fact]
    public void A_code_matches_whatever_its_case_spaces_and_dashes_and_nothing_once_retired()
    {
        var code = new SetupCode();
        Assert.False(code.Matches("anything"));

        string shown = code.Arm(null)!;
        Assert.False(code.PresetIsWeak);
        Assert.Matches(MadeCode(), shown);
        Assert.True(code.Required);
        Assert.True(code.Matches(shown));
        Assert.True(code.Matches($" {shown.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal)} "));
        Assert.False(code.Matches(null));
        Assert.False(code.Matches(string.Empty));
        Assert.False(code.Matches("--"));
        Assert.False(code.Matches(shown[..^1]));

        code.Retire();
        Assert.False(code.Required);
        Assert.False(code.Matches(shown));
    }

    [Fact]
    public void A_preset_is_normalised_like_what_is_typed_and_is_not_given_back()
    {
        var code = new SetupCode();

        Assert.Null(code.Arm("abc-def"));
        Assert.True(code.PresetIsWeak);
        Assert.True(code.Matches("ABCDEF"));
        Assert.True(code.Matches("a b c d e f"));
    }
}
