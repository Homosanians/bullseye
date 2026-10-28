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

    [Theory]
    [InlineData("ter:InvalidArgVal", "InvalidArgVal")]
    [InlineData("TimeoutNotSupported", "TimeoutNotSupported")]
    [InlineData("env:Receiver", null)]
    [InlineData("ter:Something the camera made up", null)]
    [InlineData(null, null)]
    public void A_fault_code_is_named_only_when_it_is_a_known_onvif_fault(string? code, string? expected) =>
        Assert.Equal(expected, OnvifMessages.KnownFaultName(code));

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

    [Theory]
    [InlineData("ter:NotAuthorized", "Sender not authorized")]
    [InlineData("wsse:FailedAuthentication", "The security token could not be authenticated")]
    [InlineData("ter:Unknown", "Wrong username or password; not authorized")]
    public async Task A_fault_that_speaks_of_authorization_is_a_refused_login(string subcode, string text)
    {
        OnvifException failure = await FailureOfAsync(_ => Reply(HttpStatusCode.BadRequest, FaultOf(subcode, text)));

        Assert.True(failure.IsLoginRefused);
        Assert.Equal(OnvifFailure.Fault, failure.Failure);
        Assert.Equal(subcode, failure.FaultCode);
    }

    [Theory]
    [InlineData("NotAuthorized", "x", true)]
    [InlineData("ter:NOTAUTHORIZED", "anything", true)]
    [InlineData("a:b:FailedAuthentication", "anything", true)]
    [InlineData("wsse:Unauthorized", "anything", true)]
    [InlineData("ter:ActionNotSupported", "user is unauthorized for this action", false)]
    [InlineData("ter:NoProfile", "Profile not authorized for stream", false)]
    [InlineData("ter:InvalidArgVal", "invalid user argument", false)]
    [InlineData("ter:Unknown", "Wrong username or password; not authorized", true)]
    [InlineData("env:Sender", "Authentication failed", true)]
    [InlineData(null, "Invalid username or password", true)]
    [InlineData(null, "Bad credentials", true)]
    [InlineData(null, "Request is Unauthorised", true)]
    [InlineData(null, "Not Authorised", true)]
    [InlineData(null, "invalid password", true)]
    [InlineData(null, "The user is not authorizedly named", false)]
    [InlineData(null, "Profile token invalid", false)]
    [InlineData(null, "Sender not supported", false)]
    [InlineData(null, null, false)]
    public void Authorization_is_read_from_the_code_first_and_the_wording_only_without_a_known_code(string? code, string? text, bool refused)
    {
        Assert.Equal(refused, OnvifMessages.IsAuthorizationFault(text, code));
    }

    [Fact]
    public void A_very_long_fault_is_read_in_bounded_time()
    {
        string text = new string('x', 5_000_000) + " not authorized";

        Assert.False(OnvifMessages.IsAuthorizationFault(text, null));

        // A code of absurd length is not a code: the wording decides.
        Assert.True(OnvifMessages.IsAuthorizationFault("not authorized", new string('c', 5_000_000)));
    }

    [Fact]
    public async Task Http_401_is_a_refused_login_whatever_the_body()
    {
        OnvifException failure = await FailureOfAsync(_ => Reply(HttpStatusCode.Unauthorized, "<html>401</html>"));

        Assert.True(failure.IsLoginRefused);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Any_other_error_status_and_any_other_fault_are_not_a_refused_login(HttpStatusCode status)
    {
        Assert.False((await FailureOfAsync(_ => Reply(status, "<html/>"))).IsLoginRefused);
        Assert.False((await FailureOfAsync(_ => Reply(HttpStatusCode.BadRequest, FaultOf("ter:ActionNotSupported", "Not supported")))).IsLoginRefused);
        Assert.False(new OnvifException("plain").IsLoginRefused);
    }

    [Fact]
    public async Task A_camera_that_does_not_answer_in_time_is_unreachable_and_cancelling_is_still_cancelling()
    {
        OnvifException slow = await FailureOfAsync(_ => throw new TaskCanceledException("timeout", new TimeoutException()));
        Assert.Equal(OnvifFailure.Unreachable, slow.Failure);
        Assert.False(slow.IsLoginRefused);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var handler = new StubHandler(_ => throw new OperationCanceledException(cancelled.Token));
        using var http = new HttpClient(handler);
        var client = new OnvifClient(http, new Uri("http://192.0.2.10/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetDeviceInformationAsync(cancelled.Token));
    }

    [Fact]
    public async Task No_failure_message_holds_the_password_or_the_cameras_words()
    {
        OnvifException refused = await FailureOfAsync(_ => Reply(HttpStatusCode.Unauthorized, "denied for viewer:sim-password"));
        OnvifException fault = await FailureOfAsync(_ => Reply(HttpStatusCode.BadRequest, FaultOf("ter:Odd", "echo viewer sim-password at nvr7.corp.example")));

        Assert.DoesNotContain("sim-password", refused.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("sim-password", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("nvr7.corp.example", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ter:Odd", fault.Message, StringComparison.Ordinal);
        Assert.Contains("nvr7.corp.example", fault.FaultText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_profile_carries_its_frame_rate_limit_when_the_camera_gives_one()
    {
        const string Reply = "<a><Profiles token=\"p1\"><Name>Main</Name><VideoEncoderConfiguration><Encoding>H264</Encoding>"
            + "<Resolution><Width>1920</Width><Height>1080</Height></Resolution><RateControl><FrameRateLimit>20</FrameRateLimit></RateControl>"
            + "</VideoEncoderConfiguration></Profiles><Profiles token=\"p2\"><Name>Sub</Name></Profiles></a>";

        IReadOnlyList<MediaProfile> profiles = OnvifMessages.ParseProfiles(Reply);

        Assert.Equal(new MediaProfile("p1", "Main", "H264", 1920, 1080, 20), profiles[0]);
        Assert.Equal(new MediaProfile("p2", "Sub", null, null, null), profiles[1]);
    }

    private static string FaultOf(string subcode, string text) =>
        $"<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>{subcode}</s:Value></s:Subcode></s:Code><s:Reason><s:Text>{text}</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>";

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    private static async Task<OnvifException> FailureOfAsync(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        using var handler = new StubHandler(respond);
        using var http = new HttpClient(handler);
        var client = new OnvifClient(http, new Uri("http://192.0.2.10/onvif/device_service"), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        client.SetCredentials("viewer", "sim-password");

        return await Assert.ThrowsAsync<OnvifException>(() => client.GetDeviceInformationAsync(CancellationToken.None));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
