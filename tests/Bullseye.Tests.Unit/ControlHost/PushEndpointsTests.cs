using Bullseye.Control.Host.Notifications;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PushEndpointsTests
{
    private static readonly string[] None = [];

    [Theory]
    [InlineData("https://192.0.2.5/x")]
    [InlineData("http://fcm.googleapis.com/x")]
    [InlineData("https://fcm.googleapis.com.evil.example/x")]
    [InlineData("https://user:pw@fcm.googleapis.com/x")]
    [InlineData("https://localhost/x")]
    [InlineData("https://evilgoogleapis.com/x")]
    [InlineData("https://googleapis.com/x")]
    [InlineData("https://fcm.googleapis.com:8443/x")]
    [InlineData("https://fcm.googleapis.com./x")]
    [InlineData("ftp://fcm.googleapis.com/x")]
    public void A_subscription_endpoint_outside_the_push_services_is_refused(string endpoint)
    {
        Assert.False(PushEndpoints.IsAllowed(new Uri(endpoint), None));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://web.push.apple.com/abc")]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc")]
    [InlineData("https://FCM.GoogleAPIs.com/fcm/send/abc")]
    [InlineData("https://wns2-par02p.notify.windows.com/w/?token=abc")]
    [InlineData("https://autopush.prod.mozaws.net/abc")]
    public void A_known_push_service_is_taken(string endpoint)
    {
        Assert.True(PushEndpoints.IsAllowed(new Uri(endpoint), None));
    }

    [Fact]
    public void A_host_and_port_listed_for_tests_is_taken_and_only_that_one()
    {
        string[] extra = ["push.test:8443"];

        Assert.True(PushEndpoints.IsAllowed(new Uri("https://push.test:8443/x"), extra));
        Assert.True(PushEndpoints.IsAllowed(new Uri("https://PUSH.test:8443/x"), extra));
        Assert.False(PushEndpoints.IsAllowed(new Uri("https://push.test/x"), extra));
        Assert.False(PushEndpoints.IsAllowed(new Uri("https://push.test:9443/x"), extra));
        Assert.False(PushEndpoints.IsAllowed(new Uri("https://other.push.test:8443/x"), extra));
        Assert.False(PushEndpoints.IsAllowed(new Uri("http://push.test:8443/x"), extra));
        Assert.False(PushEndpoints.IsAllowed(new Uri("https://u:p@push.test:8443/x"), extra));
    }

    [Fact]
    public void A_log_names_the_service_and_never_the_device()
    {
        Assert.Equal(".googleapis.com", PushEndpoints.ForLog("https://fcm.googleapis.com/fcm/send/SECRET"));
        Assert.Equal("other", PushEndpoints.ForLog("https://192.0.2.5/SECRET"));
        Assert.Equal("other", PushEndpoints.ForLog("not an address SECRET"));
    }
}
