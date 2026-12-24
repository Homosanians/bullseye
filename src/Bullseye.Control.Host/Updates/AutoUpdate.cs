using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Updates;

/// <summary>The schedule's settings: <c>updates.auto</c>, <c>updates.window</c>, <c>time.zone</c>, <c>updates.channel</c> and <c>updates.min_age_days</c>.</summary>
public sealed record AutoUpdateSettings(UpdateAuto Mode, TimeOnly Window, TimeZoneInfo Zone, UpdateChannel Channel, int MinAgeDays);

/// <summary>What one pass of the schedule did.</summary>
public enum AutoUpdatePass
{
    /// <summary><c>updates.auto</c> is off: nothing is asked (the default).</summary>
    Off,

    /// <summary>A development build is updated by its own deploy, never by the schedule.</summary>
    DevelopmentBuild,

    OutsideWindow,

    /// <summary>The version check offers no release.</summary>
    NothingOffered,

    /// <summary>The updater is absent, busy, has a request waiting, or was left failed for an admin.</summary>
    UpdaterNotIdle,

    /// <summary>The updater's history is there but cannot be read: whether the release was rolled back here is unknown.</summary>
    HistoryUnreadable,

    /// <summary>The schedule asked already in this window.</summary>
    AlreadyTried,

    /// <summary>The release is not one the schedule may install (<see cref="UpdateWindow.MayAutoInstall"/>).</summary>
    NotAllowed,

    /// <summary>The release has not been out <c>updates.min_age_days</c> yet, or its date is not known.</summary>
    TooNew,

    Requested,

    /// <summary><see cref="UpdaterLink.Request"/> refused (an update began between the look and the write).</summary>
    Refused,
}

/// <summary>
/// Automatic updates. Only with <c>updates.auto</c> set to install (notify, the
/// default, only tells; off does neither), and only once the release has been out <c>updates.min_age_days</c> (the staging channel does not wait). Every
/// <see cref="Interval"/>, in the window (<see cref="UpdateWindow"/>), it writes the request <b>Update now</b> writes, with
/// <c>requestedBy: schedule</c>, through <see cref="UpdaterLink.Request"/>: the updater checks the release again (its signature, its
/// compose contract, a version it rolled back) and refuses what it would refuse from an admin. The schedule asks only while the updater is
/// idle, so never while another update waits or runs, and never while the last one is left failed for an admin; only for the release the
/// version check offers with one click on the chosen channel; never for a version rolled back here; and at most once a window, by its own
/// memory and by the updater's history, so a restart in the window (an update restarts Bullseye) does not ask again.
/// <para>
/// Each request is audited as the system, named <see cref="ActorName"/>. Each update that ends is said once in the log, with who asked: a
/// pass as information, anything else as a warning.
/// </para>
/// </summary>
public sealed partial class AutoUpdate : BackgroundService
{
    /// <summary>The name the audit log gives the schedule (a system actor).</summary>
    public const string ActorName = "Automatic updates";

    /// <summary>How often the schedule looks: several times in each one-hour window.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    // An update's outcome lands within the gate's longest wait of the start it caused; older ones were said by an earlier process.
    private static readonly TimeSpan OutcomesSince = TimeSpan.FromHours(1);

    private readonly UpdaterLink _link;
    private readonly Func<AutoUpdateSettings> _settings;
    private readonly Func<UpdateOfferModel?> _offer;
    private readonly bool _development;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly DateTimeOffset _started;
    private readonly HashSet<string> _said = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly Action<UpdateOutcome>? _tell;
    private DateTimeOffset? _askedAt;

    public AutoUpdate(
        UpdaterLink link,
        Func<AutoUpdateSettings> settings,
        Func<UpdateOfferModel?> offer,
        bool developmentBuild,
        IAuditLog audit,
        TimeProvider time,
        ILogger logger,
        Action<UpdateOutcome>? tell = null)
    {
        _tell = tell;
        _link = link ?? throw new ArgumentNullException(nameof(link));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _offer = offer ?? throw new ArgumentNullException(nameof(offer));
        _development = developmentBuild;
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _started = time.GetUtcNow();
    }

    /// <summary>
    /// How the host tells admins of an automatic outcome: one finished <c>update_ended</c> system event about no
    /// camera, so the existing notification path tells admins alone (push and e-mail by default) and the Events feed shows it to admins
    /// alone; and one audit entry as the system, named <see cref="ActorName"/>. Once per request id, also across restarts: an event of
    /// that request already kept is not kept again. Its words hold versions only, never a name or an address.
    /// </summary>
    public static Action<UpdateOutcome> TellerOf(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Store.EventStore store = services.GetRequiredService<Store.EventStore>();
        Events.OpenEvents events = services.GetRequiredService<Events.OpenEvents>();
        IAuditLog audit = services.GetRequiredService<IAuditLog>();
        TimeProvider time = services.GetRequiredService<TimeProvider>();
        var random = System.Security.Cryptography.RandomNumberGenerator.Create();
        return outcome =>
        {
            DateTimeOffset at = outcome.At ?? time.GetUtcNow();
            bool kept = store.List(new Store.EventQuery(at.AddDays(-2), null, EventSources.System, SystemEventKinds.UpdateEnded, null, null, 200))
                .Any(e => e.Data.GetValueOrDefault(UpdateData.Request) == outcome.Id);
            if (kept)
            {
                return;
            }

            string to = outcome.To ?? "the new release";
            string from = outcome.From ?? "the earlier release";
            (EventSeverity severity, string message) = outcome.State switch
            {
                "updated" => (EventSeverity.Info, $"Automatic updates installed Bullseye {to}; it records again."),
                "rolled-back" => (EventSeverity.Warning, $"The automatic update to Bullseye {to} was rolled back: {from} runs again, and {to} is not installed automatically again."),
                _ => (EventSeverity.Error, $"The automatic update to Bullseye {to} failed, and {from} did not record again by itself either. It waits for you in Settings, System, Updates."),
            };
            var data = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UpdateData.Request] = outcome.Id,
                [UpdateData.Outcome] = outcome.State,
                [UpdateData.From] = outcome.From ?? string.Empty,
                [UpdateData.To] = outcome.To ?? string.Empty,
            };
            events.Record(new BoxEvent(EventIds.New(at, random), EventSources.System, SystemEventKinds.UpdateEnded, null, severity, at, at, message, data));
            try
            {
                audit.Write(new AuditEntry(AuditActions.UpdateEnded, "done", "system", null, ActorName, null, outcome.Id, string.Create(CultureInfo.InvariantCulture, $"{message} (request {outcome.Id})"), null));
            }
#pragma warning disable CA1031 // The event is kept; the audit never undoes it.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Dropped, as the audit log drops a full queue.
            }
        };
    }

    /// <summary>The schedule as the host makes it: the global settings, the version check's offer, the host's audit, clock and log.</summary>
    public static AutoUpdate Create(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Store.SettingsStore settings = services.GetRequiredService<Store.SettingsStore>();
        UpdateCheck check = services.GetRequiredService<UpdateCheck>();
        UpdaterLink link = services.GetRequiredService<UpdaterLink>();
        ControlOptions options = services.GetRequiredService<ControlOptions>();
        return new AutoUpdate(
            link,
            () =>
            {
                EffectiveSettings resolved = settings.ResolveGlobal().Settings;
                TimeOnly window = TimeOnly.TryParseExact(resolved.UpdatesWindow, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly at)
                    ? at
                    : new TimeOnly(3, 0);
                return new AutoUpdateSettings(resolved.UpdatesAuto, window, resolved.TimeZone, resolved.UpdatesChannel, resolved.UpdatesMinAgeDays);
            },
            () => Api.UpdatesApi.Offer(check, link.Read(), settings, options),
            check.IsDevelopmentBuild,
            services.GetRequiredService<IAuditLog>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            TellerOf(services));
    }

    /// <summary>One look: says the outcomes that ended since, then asks for the release when everything allows it.</summary>
    public AutoUpdatePass RunOnce()
    {
        lock (_gate)
        {
            IReadOnlyList<UpdateOutcome>? history = _link.History();
            if (history is not null)
            {
                SayOutcomes(history);
            }

            return Decide(history);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            try
            {
                RunOnce();
            }
#pragma warning disable CA1031 // A pass that fails must not end the schedule: the next one looks again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                PassFailed(_logger, error.GetType().Name);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private AutoUpdatePass Decide(IReadOnlyList<UpdateOutcome>? history)
    {
        AutoUpdateSettings settings = _settings();
        if (settings.Mode != UpdateAuto.Install)
        {
            return AutoUpdatePass.Off;
        }

        if (_development)
        {
            return AutoUpdatePass.DevelopmentBuild;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (UpdateWindow.OpenedAt(now, settings.Zone, settings.Window) is not { } opened)
        {
            return AutoUpdatePass.OutsideWindow;
        }

        if (_offer() is not { } offer)
        {
            return AutoUpdatePass.NothingOffered;
        }

        if (_link.Read().Presence != "idle")
        {
            return AutoUpdatePass.UpdaterNotIdle;
        }

        if (history is null)
        {
            return AutoUpdatePass.HistoryUnreadable;
        }

        if (_askedAt >= opened || history.Any(ended => ended.Automatic && ended.At >= opened))
        {
            return AutoUpdatePass.AlreadyTried;
        }

        if (!UpdateWindow.MayAutoInstall(offer, settings.Channel, history))
        {
            return AutoUpdatePass.NotAllowed;
        }

        // Out long enough (updates.min_age_days), by the date its release.json gives; no date known, no install. Staging does not wait:
        // only its newest build is offered, and a new one comes with each merge, so one would seldom grow old enough.
        int minAgeDays = settings.Channel == UpdateChannel.Staging ? 0 : Math.Max(0, settings.MinAgeDays);
        if (offer.Published is not { } published || now - published < TimeSpan.FromDays(minAgeDays))
        {
            return AutoUpdatePass.TooNew;
        }

        UpdateRequestResult result = _link.Request(offer.Version, "schedule");
        if (result.Refusal != UpdateRequestRefusal.None)
        {
            return AutoUpdatePass.Refused;
        }

        _askedAt = now;
        Asked(_logger, offer.Version, result.Id!);
        try
        {
            _audit.Write(new AuditEntry(
                AuditActions.UpdateRequested,
                "done",
                "system",
                null,
                ActorName,
                null,
                result.Id,
                string.Create(CultureInfo.InvariantCulture, $"{ActorName} asked to update Bullseye to {offer.Version} in the window from {settings.Window:HH\\:mm} (request {result.Id})."),
                null));
        }
#pragma warning disable CA1031 // The request is written; the audit never undoes it.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Dropped, as the audit log drops a full queue.
        }

        return AutoUpdatePass.Requested;
    }

    // Each update that ended since this process started (less an hour: the outcome of the update that started it comes after), once.
    private void SayOutcomes(IReadOnlyList<UpdateOutcome> history)
    {
        foreach (UpdateOutcome ended in history)
        {
            if (ended.At is not { } at || at < _started - OutcomesSince || !_said.Add(ended.Id))
            {
                continue;
            }

            string who = ended.Automatic ? ActorName : "an admin";
            string from = ended.From ?? "the earlier release";
            string to = ended.To ?? "the new release";
            if (ended.State == "updated")
            {
                Updated(_logger, from, to, who);
            }
            else
            {
                Ended(_logger, to, ended.State, who);
            }

            // Admins are told of what automatic updates did: installed, rolled back or failed. An interrupted or refused update changed
            // nothing; an admin's own is on the card where they asked.
            if (ended.Automatic && ended.State is "updated" or "rolled-back" or "failed")
            {
                try
                {
                    _tell?.Invoke(ended);
                }
#pragma warning disable CA1031 // Telling must not stop the schedule; the next look tries again (the outcome stays unsaid).
                catch (Exception error)
#pragma warning restore CA1031
                {
                    _said.Remove(ended.Id);
                    PassFailed(_logger, error.GetType().Name);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Automatic updates asked to update Bullseye to {Version} (request {Id})")]
    private static partial void Asked(ILogger logger, string version, string id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bullseye was updated from {From} to {To}, asked for by {Who}")]
    private static partial void Updated(ILogger logger, string from, string to, string who);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The update to Bullseye {To} ended {State}, asked for by {Who}. Settings, System, Updates says why")]
    private static partial void Ended(ILogger logger, string to, string state, string who);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pass of automatic updates failed ({Error}); the next one looks again")]
    private static partial void PassFailed(ILogger logger, string error);
}
