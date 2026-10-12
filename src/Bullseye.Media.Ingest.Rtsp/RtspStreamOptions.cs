using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// What is needed to pull one stream of one camera. Not a record on purpose: a record
/// prints every member, and this holds a password.
/// </summary>
public sealed class RtspStreamOptions
{
    /// <summary>Camera id, as used in segment paths. Goes into the logging scope.</summary>
    public required string CameraId { get; init; }

    public required StreamRole Role { get; init; }

    /// <summary>
    /// The <c>rtsp://</c> address. A user name and password may be given here or in
    /// <see cref="UserName"/> and <see cref="Password"/>; the properties win.
    /// </summary>
    public required Uri Address { get; init; }

    public string? UserName { get; init; }

    public string? Password { get; init; }

    /// <summary>Set to false to leave the audio track alone even when the camera offers one.</summary>
    public bool ReceiveAudio { get; init; } = true;

    /// <summary>
    /// No packet of any kind for this long ends the session. It also bounds the TCP connect
    /// and every step of the handshake, because the library reports none of these failures.
    /// </summary>
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The longest gap between keep-alive requests. A camera that announces a shorter session
    /// timeout is pinged at half that timeout instead.
    /// </summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The first wait before reconnecting; it doubles after every failed attempt.</summary>
    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The cap on the wait. Low, because backoff after the camera returns is lost footage.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The stream role as it appears in logs and paths.</summary>
    public string RoleName => Role == StreamRole.Main ? "main" : "sub";
}
