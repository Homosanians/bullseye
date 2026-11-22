using System.Collections.Concurrent;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// What the state of a camera is worked out from, besides what the media core said: the time, how long
/// a camera may be without frames before it counts as unreachable, whether its login cannot be opened,
/// and since when it has not been receiving (null: it is receiving, or this is not known).
/// </summary>
public sealed record CameraStateInput(DateTimeOffset Now, TimeSpan StreamDownAfter, bool NeedsLogin, DateTimeOffset? NotReceivingSince, bool WasConnected = false)
{
    /// <summary>What a reader that knows nothing more assumes: just started to not receive, nothing refused.</summary>
    public static CameraStateInput Fresh(DateTimeOffset now) => new(now, CameraStates.DefaultStreamDownAfter, false, now);
}

/// <summary>
/// Keeps, in memory, since when each camera has not been receiving, and builds the
/// <see cref="CameraStateInput"/> of a device. A restart of the control host forgets every time, so a
/// camera starts as connecting and turns unreachable only after the delay has passed again. It resets
/// on any receiving.
/// </summary>
public sealed class CameraStates(TimeProvider time)
{
    /// <summary>The offline delay when a caller names none: 30 seconds, the built-in value of <c>health.stream_down_after</c>.</summary>
    public static readonly TimeSpan DefaultStreamDownAfter = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _notReceivingSince = new(StringComparer.Ordinal);

    // Cameras that received at some point since the host started, or since they were last switched on.
    private readonly ConcurrentDictionary<string, bool> _everReceived = new(StringComparer.Ordinal);

    /// <summary>One device as the API shows it, from what the media link last knew.</summary>
    public DeviceModel Model(CameraRecord camera, MediaLinkSnapshot known, EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(known);
        Wire.StatusReply? status = known.Reachable ? known.Status : null;
        return DeviceApi.Model(camera, status, settings, InputOf(camera, status, known.NeedsLogin.Contains(camera.Id), settings.Mode == RecordingMode.Never, settings.StreamDownAfter));
    }

    /// <summary>Forgets a camera that was deleted.</summary>
    public void Forget(string cameraId)
    {
        _notReceivingSince.TryRemove(cameraId, out _);
        _everReceived.TryRemove(cameraId, out _);
    }

    /// <summary>
    /// Notes whether the camera is receiving now and says since when it has not been, and whether it has
    /// received since the host started. <paramref name="streamDownAfter"/> is the camera's <c>health.stream_down_after</c>.
    /// </summary>
    public CameraStateInput InputOf(CameraRecord camera, Wire.StatusReply? status, bool needsLogin, bool disabled = false, TimeSpan? streamDownAfter = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        DateTimeOffset now = time.GetUtcNow();
        TimeSpan delay = streamDownAfter ?? DefaultStreamDownAfter;
        if (disabled)
        {
            // Switched off: nothing is expected, so the count starts again when it is switched on.
            _notReceivingSince.TryRemove(camera.Id, out _);
            _everReceived.TryRemove(camera.Id, out _);
            return new CameraStateInput(now, delay, needsLogin, null);
        }

        bool wasConnected = _everReceived.ContainsKey(camera.Id);
        if (status is null)
        {
            // Not known: neither starts nor resets the count.
            return new CameraStateInput(now, delay, needsLogin, _notReceivingSince.TryGetValue(camera.Id, out DateTimeOffset kept) ? kept : now, wasConnected);
        }

        Wire.StreamStatus[] own = [.. status.Streams.Where(stream => stream.CameraId == camera.Id)];
        if (own.Any(stream => stream.State == Wire.StreamStatusState.Receiving))
        {
            _notReceivingSince.TryRemove(camera.Id, out _);
            _everReceived[camera.Id] = true;
            return new CameraStateInput(now, delay, needsLogin, null, true);
        }

        DateTimeOffset since = _notReceivingSince.GetOrAdd(camera.Id, now);

        // A frame seen after the first look (between two looks) moves the start to it.
        foreach (Wire.StreamStatus stream in own.Where(stream => stream.HasLastFrameUnixMs))
        {
            DateTimeOffset frame = DateTimeOffset.FromUnixTimeMilliseconds(stream.LastFrameUnixMs);
            if (frame > since && frame <= now)
            {
                since = frame;
            }
        }

        return new CameraStateInput(now, delay, needsLogin, since, wasConnected);
    }
}

/// <summary>The words that say why a camera needs attention. The health alerts use the same.</summary>
public static class CameraAttention
{
    public static string LoginMessage(bool runsSomething) => runsSomething
        ? "This camera's login cannot be opened: the key file is not the one it was saved with. The recorder goes on with the login it last had; enter the login again."
        : "This camera's login cannot be opened: the key file is not the one it was saved with. It is not recorded until its login is entered again.";

    public static string CertificateMessage(bool hasTrustedCertificate) => hasTrustedCertificate
        ? "The camera presents another HTTPS certificate than the one you trusted, so Bullseye does not connect to its ONVIF service with it. Recording goes on. Compare the fingerprints in the camera's settings."
        : "The camera presents an HTTPS certificate this server does not trust, so Bullseye does not connect to its ONVIF service. Recording goes on. Check the certificate in the camera's settings.";
}
