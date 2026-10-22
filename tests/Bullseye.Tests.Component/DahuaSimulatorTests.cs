using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The real ONVIF client against the simulator's Dahua-shaped camera: ONVIF over HTTPS (its own port, a
/// self-signed certificate that these tests accept because the simulator is the one thing they talk to), one
/// H.265 main profile, and a <c>cam/realmonitor</c> stream address with the query Dahua writes.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class DahuaSimulatorTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        // Only the simulator's own self-signed certificate (tools/CameraSim/Onvif/SimulatedCertificates.cs).
        SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.Subject == "CN=CameraSim HTTPS camera, O=CameraSim" },
    })
    {
        Timeout = Patience,
    };

    public void Dispose() => _http.Dispose();

    [OnvifSimulatorFact]
    public async Task The_client_reads_the_dahua_camera_over_https_and_its_stream_address_needs_no_login_taken_out()
    {
        var client = new OnvifClient(_http, OnvifSim.DahuaDeviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        using var patience = new CancellationTokenSource(Patience);

        await client.SyncClockAsync(patience.Token);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        DeviceInformation information = await client.GetDeviceInformationAsync(patience.Token);
        Uri media = await client.GetMediaServiceAsync(patience.Token);
        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, patience.Token);

        Assert.Equal(("Dahua", "DH-IPC-SIM-H265"), (information.Manufacturer, information.Model));
        Assert.Equal(Uri.UriSchemeHttps, media.Scheme);
        MediaProfile profile = Assert.Single(profiles);
        Assert.Equal(("MediaProfile00000", "H265"), (profile.Token, profile.Encoding));

        Uri written = await client.GetStreamUriAsCameraWroteItAsync(media, profile.Token, patience.Token);
        Assert.Equal($"/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", written.PathAndQuery);
        StreamLogin.Taken taken = StreamLogin.Take(written.OriginalString);
        Assert.False(taken.HasLogin);
        Assert.False(SecretRedactor.HoldsLogin(written));
        Assert.Equal(written.PathAndQuery, StreamAddress.Clean(written, OnvifSim.DahuaDeviceService).PathAndQuery);
    }
}
