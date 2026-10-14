using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>An exception no route caught: the answer says nothing about it, and the log has its types and stack but no message.</summary>
public class RequestFailureTests
{
    private const string Outer = "outer-marker-3c9d";
    private const string Inner = "inner-marker-b41e";

    [Fact]
    public async Task A_failure_is_a_500_of_our_type_and_its_messages_reach_neither_the_answer_nor_the_log()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
            app.MapApi().MapGet("boom", IResult () => throw new InvalidOperationException(Outer, new IOException(Inner))).RequireAccess(AccessAction.AddCamera));
        await host.SignInAsync();

        using HttpResponseMessage answer = await host.Client.GetAsync("api/v1/boom");
        string text = await answer.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
        Assert.Equal("application/problem+json", answer.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Problems.Internal, JsonDocument.Parse(text).RootElement.GetProperty("type").GetString());
        string logs = host.Logs.Text;
        foreach (string marker in new[] { Outer, Inner })
        {
            Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, logs, StringComparison.Ordinal);
        }

        CapturedLogs.Line line = Assert.Single(host.Logs.Lines, line => line.Level >= LogLevel.Error);
        Assert.Contains("System.InvalidOperationException <- System.IO.IOException", line.Message, StringComparison.Ordinal);
        Assert.Contains("api/v1/boom", line.Message, StringComparison.Ordinal);
        Assert.Contains("RequestFailureTests", line.Message, StringComparison.Ordinal);
    }

    /// <summary>What Kestrel throws from a body read for a malformed, too slow or too long body, on a route that needs no session.</summary>
    [Theory]
    [InlineData(400, HttpStatusCode.BadRequest)]
    [InlineData(408, HttpStatusCode.RequestTimeout)]
    [InlineData(413, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(431, HttpStatusCode.BadRequest)]
    public async Task A_request_the_server_could_not_read_is_answered_with_its_status_and_logged_without_a_stack(int thrown, HttpStatusCode expected)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
            app.MapApi().MapPost("read-body", IResult () => throw new BadHttpRequestException(Outer, thrown)).AllowWithoutSession());

        using HttpResponseMessage answer = await host.Client.PostAsync("api/v1/read-body", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        string text = await answer.Content.ReadAsStringAsync();

        Assert.Equal(expected, answer.StatusCode);
        Assert.Equal(Problems.Validation, JsonDocument.Parse(text).RootElement.GetProperty("type").GetString());
        Assert.DoesNotContain(Outer, text + host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Level >= LogLevel.Warning);
        CapturedLogs.Line line = Assert.Single(host.Logs.Lines, line => line.Message.Contains("could not be read", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("api/v1/read-body", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", line.Message, StringComparison.Ordinal);
        Assert.Null(line.Exception);
    }
}
