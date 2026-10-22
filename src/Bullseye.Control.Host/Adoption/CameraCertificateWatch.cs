using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Adoption;

/// <summary>
/// Notices when an adopted HTTPS camera's certificate changes, so that its panel and
/// <c>camera-certificate-changed</c> say so before anything else needs the camera's ONVIF service: every
/// <see cref="Period"/>, each camera whose device service is HTTPS is asked for its clock, which needs no
/// login and sends none. The handshake is judged like every other (<see cref="CameraCertificates"/>),
/// which keeps what it saw; nothing is read here but whether the connection opened.
/// </summary>
public sealed class CameraCertificateWatch(CameraStore cameras, CameraCertificates certificates, OnvifPortCheck check, TimeProvider time, ILogger logger) : BackgroundService
{
    /// <summary>How often the certificates are looked at.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Lock _gate = new();

    /// <summary>Asks every HTTPS camera once, one after the other: a box has a few of them.</summary>
    public async Task CheckAsync(CancellationToken cancellation)
    {
        try
        {
            foreach (CameraRecord camera in cameras.List())
            {
                if (camera.DeviceService is not { Scheme: "https" } service)
                {
                    continue;
                }

                try
                {
                    await check(service, cancellation).ConfigureAwait(false);
                }
                catch (CameraAddressRefusedException)
                {
                    // Its address is no longer on a local network; nothing is sent to it.
                }
            }
        }
        finally
        {
            // What the handshakes saw is written now, not left to whoever asks next.
            certificates.Flush();
        }
    }

    /// <summary>Says that a camera was adopted, which may be one to watch. While there is none, no timer runs.</summary>
    public void Wake()
    {
        lock (_gate)
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
    }

    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                if (!cameras.List().Any(camera => camera.DeviceService is { Scheme: "https" }))
                {
                    await _wake.WaitAsync(stoppingToken).ConfigureAwait(false);
                    continue;
                }

                await Task.Delay(Period, time, stoppingToken).ConfigureAwait(false);
                try
                {
                    await CheckAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    ControlLog.CertificateWatchFailed(logger, error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }
}
