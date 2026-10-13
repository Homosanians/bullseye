using System.Net;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>
/// What a failed request says about itself apart from its message. A caller that must not
/// print a camera's own words, as the camera probe must not, words the failure from these.
/// </summary>
public class OnvifFailureTests
{
    private const string Fault = """
        <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:ter="http://www.onvif.org/ver10/error">
          <env:Body><env:Fault><env:Code><env:Value>env:Sender</env:Value>
            <env:Subcode><env:Value>ter:NotAuthorized</env:Value></env:Subcode></env:Code>
            <env:Reason><env:Text xml:lang="en">Sender not Authorized</env:Text></env:Reason></env:Fault></env:Body>
        </env:Envelope>
        """;

    [Fact]
    public async Task A_fault_gives_its_code_and_its_text_apart()
    {
        OnvifException failure = await FailureOfAsync(_ => Reply(HttpStatusCode.BadRequest, Fault));

        Assert.Equal(OnvifFailure.Fault, failure.Failure);
        Assert.Equal("ter:NotAuthorized", failure.FaultCode);
        Assert.Equal("Sender not Authorized", failure.FaultText);
        Assert.Equal(400, failure.HttpStatus);
    }

    [Fact]
    public async Task A_401_without_a_fault_is_a_rejected_login()
    {
        OnvifException failure = await FailureOfAsync(_ => Reply(HttpStatusCode.Unauthorized, string.Empty));

        Assert.Equal(OnvifFailure.LoginRejected, failure.Failure);
        Assert.Equal(401, failure.HttpStatus);
        Assert.Null(failure.FaultCode);
    }

    [Fact]
    public async Task Another_error_status_is_given_as_its_number()
    {
        OnvifException failure = await FailureOfAsync(_ => Reply(HttpStatusCode.ServiceUnavailable, "busy"));

        Assert.Equal(OnvifFailure.HttpStatus, failure.Failure);
        Assert.Equal(503, failure.HttpStatus);
    }

    [Fact]
    public async Task A_camera_that_cannot_be_reached_keeps_the_error_underneath()
    {
        var refused = new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (192.0.2.10:80)");

        OnvifException failure = await FailureOfAsync(_ => throw refused);

        Assert.Equal(OnvifFailure.Unreachable, failure.Failure);
        Assert.Same(refused, failure.InnerException);
        Assert.Null(failure.HttpStatus);
    }

    [Fact]
    public void A_reply_that_is_not_xml_is_an_unreadable_reply()
    {
        OnvifException failure = Assert.Throws<OnvifException>(() => OnvifMessages.ParseStreamUri("garbage"));

        Assert.Equal(OnvifFailure.UnreadableReply, failure.Failure);
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    private static async Task<OnvifException> FailureOfAsync(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        using var handler = new StubHandler(respond);
        using var http = new HttpClient(handler);
        var client = new OnvifClient(http, new Uri("http://192.0.2.10/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);

        return await Assert.ThrowsAsync<OnvifException>(() => client.GetDeviceInformationAsync(CancellationToken.None));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
