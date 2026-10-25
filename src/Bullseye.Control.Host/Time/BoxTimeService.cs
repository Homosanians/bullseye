using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Time;

/// <summary>Asks an NTP server for the time. The product's is <see cref="SntpClient.QueryAsync"/>; a test's answers what the test set, so no test reaches a network.</summary>
public delegate Task<NtpAnswer?> NtpQuery(string server, CancellationToken cancellation);

/// <summary>How the last look at the NTP server went.</summary>
public enum NtpCheckState
{
    /// <summary>The box has not asked this server yet.</summary>
    Unchecked,

    /// <summary>The server answered.</summary>
    Ok,

    /// <summary>The server was asked and did not answer.</summary>
    NoAnswer,
}

/// <summary>
/// The box's own time as the API shows it: the zone and formats of the settings, the time now, and how the box's
/// clock stands against its NTP server.
/// </summary>
/// <param name="Zone">The IANA name of <c>time.zone</c>.</param>
/// <param name="NtpServer">The server that is asked: <c>clock.ntp_server</c>, or the public pool when it is not set.</param>
/// <param name="NtpOffset">The server's clock minus the box's, at the last answer; null with no answer.</param>
public sealed record BoxTimeFacts(
    string Zone,
    ClockFormat ClockFormat,
    DateFormat DateFormat,
    DateTimeOffset Now,
    string NtpServer,
    NtpCheckState NtpState,
    TimeSpan? NtpOffset,
    DateTimeOffset? NtpAnsweredAt);

/// <summary>
/// Keeps the box's NTP status: every <see cref="Period"/> (and at once when the server setting changes) the box asks the server of
/// <c>clock.ntp_server</c>, or a public pool when none is set, for its time. The box's own clock is the operating system's and is not
/// set from here; the answer is only shown. Until the first answer the state is "unchecked".
/// </summary>
public sealed class BoxTimeService : BackgroundService
{
    /// <summary>How often the server is asked.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(15);

    /// <summary>How long one question may take.</summary>
    public static readonly TimeSpan QueryLimit = TimeSpan.FromSeconds(5);

    /// <summary>The server asked when <c>clock.ntp_server</c> is not set: it is only looked at, and no camera is pointed at it.</summary>
    public const string DefaultServer = "pool.ntp.org";

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    private readonly SettingsStore _settings;
    private readonly NtpQuery _query;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private string? _askedServer;
    private DateTimeOffset _askedAt;
    private NtpCheckState _state = NtpCheckState.Unchecked;
    private TimeSpan? _offset;
    private DateTimeOffset? _answeredAt;

    public BoxTimeService(SettingsStore settings, NtpQuery query, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _settings = settings;
        _query = query;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
    }

    /// <summary>The settings and the NTP status now. Never waits for the network.</summary>
    public BoxTimeFacts Snapshot()
    {
        EffectiveSettings resolved = _settings.ResolveGlobal().Settings;
        string server = ServerOf(resolved);
        lock (_gate)
        {
            // A status is about the server that was asked: after the setting changes there is none until the next question.
            bool current = string.Equals(_askedServer, server, StringComparison.Ordinal);
            return new BoxTimeFacts(
                SettingTimeZones.NameOf(resolved.TimeZone),
                resolved.TimeClockFormat,
                resolved.TimeDateFormat,
                _time.GetUtcNow(),
                server,
                current ? _state : NtpCheckState.Unchecked,
                current ? _offset : null,
                current ? _answeredAt : null);
        }
    }

    /// <summary>Asks the server if it is due (never asked, asked <see cref="Period"/> ago, or the setting changed). The loop calls this, and a test may too.</summary>
    public async Task PassAsync(CancellationToken cancellation)
    {
        string server = ServerOf(_settings.ResolveGlobal().Settings);
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            if (string.Equals(_askedServer, server, StringComparison.Ordinal) && now - _askedAt < Period)
            {
                return;
            }

            _askedServer = server;
            _askedAt = now;
            _state = NtpCheckState.Unchecked;
            _offset = null;
            _answeredAt = null;
        }

        NtpAnswer? answer = null;
        try
        {
            answer = await _query(server, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ControlLog.NtpQueryFailed(_logger, error.GetType().Name);
        }

        lock (_gate)
        {
            if (!string.Equals(_askedServer, server, StringComparison.Ordinal))
            {
                return;
            }

            _state = answer is null ? NtpCheckState.NoAnswer : NtpCheckState.Ok;
            _offset = answer?.Offset;
            _answeredAt = answer?.At;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start, like the media link: a name that does not resolve must not delay the listener.
        await Task.Yield();
        using var timer = new PeriodicTimer(Tick, _time);
        try
        {
            do
            {
                try
                {
                    await PassAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    ControlLog.NtpQueryFailed(_logger, error.GetType().Name);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private static string ServerOf(EffectiveSettings settings) =>
        string.IsNullOrWhiteSpace(settings.ClockNtpServer) ? DefaultServer : settings.ClockNtpServer.Trim();
}
