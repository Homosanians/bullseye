namespace Bullseye.Control.Onvif;

/// <summary>
/// A camera's clock as read, with the box's clock at the two ends of the question: the camera read its clock somewhere between
/// <paramref name="SentAt"/> and <paramref name="ReceivedAt"/>, which is what the offset is worked out from.
/// </summary>
public sealed record ClockReading(SystemClock Clock, DateTimeOffset SentAt, DateTimeOffset ReceivedAt);

public sealed partial class OnvifClient
{
    /// <summary>
    /// Reads the camera's clock, which needs no login, with the time the box asked and the time it heard. The requests that follow
    /// are signed with the camera's time as read here (as <see cref="SyncClockAsync"/> does), so a reading after a set of the camera's
    /// clock is how this client learns the new time.
    /// </summary>
    /// <exception cref="OnvifException">The camera did not answer, or its answer holds no time.</exception>
    public async Task<ClockReading> ReadClockAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset sent = _time.GetUtcNow();
        string reply = await PostAsync(_deviceService, OnvifMessages.GetSystemDateAndTime, signed: false, cancellationToken).ConfigureAwait(false);
        DateTimeOffset received = _time.GetUtcNow();
        SystemClock clock = OnvifMessages.ParseSystemClock(reply)
            ?? throw new OnvifException("The camera's answer holds no time.") { Failure = OnvifFailure.UnreadableReply };
        TimeSpan trip = received - sent;
        _clockOffset = clock.UtcTime - (sent + (trip < TimeSpan.Zero ? TimeSpan.Zero : trip / 2));
        return new ClockReading(clock, sent, received);
    }

    /// <summary>
    /// Sets the camera's clock: to <paramref name="utc"/> when it is given (type <c>Manual</c>), else to follow its NTP server. Needs the camera's
    /// login. After a manual set, read the clock again before the next request that is signed.
    /// </summary>
    /// <exception cref="OnvifException">The camera refused, or did not answer.</exception>
    public async Task SetSystemDateAndTimeAsync(DateTimeOffset? utc, string timeZone, bool daylightSavings, CancellationToken cancellationToken) =>
        await PostAsync(_deviceService, OnvifMessages.SetSystemDateAndTime(utc, timeZone, daylightSavings), signed: true, cancellationToken).ConfigureAwait(false);

    /// <summary>The camera's NTP settings. Needs the camera's login.</summary>
    public async Task<NtpSettings> GetNtpAsync(CancellationToken cancellationToken) =>
        OnvifMessages.ParseNtp(await PostAsync(_deviceService, OnvifMessages.GetNtp, signed: true, cancellationToken).ConfigureAwait(false));

    /// <summary>Points the camera at one NTP server by hand. Needs the camera's login.</summary>
    /// <exception cref="OnvifException">The camera refused, or did not answer.</exception>
    public async Task SetNtpAsync(string server, CancellationToken cancellationToken) =>
        await PostAsync(_deviceService, OnvifMessages.SetNtp(server), signed: true, cancellationToken).ConfigureAwait(false);
}
