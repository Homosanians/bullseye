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
}
