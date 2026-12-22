using System.Text.Json.Serialization;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// What is known of one stream of one camera, in figures: how much it holds and what it has written lately.
/// The executor measures these from the index, so the planner need not be shown every segment; the planner
/// derives the same figures from the segments of a snapshot that holds them all.
/// </summary>
public sealed record StreamFigure(string CameraId, StreamRole Stream)
{
    /// <summary>All the closed footage of the stream, in bytes.</summary>
    public required long UsedBytes { get; init; }

    /// <summary>The bytes of the segments that ended within <see cref="SpaceBudgets.RateWindow"/> (a week).</summary>
    public long BytesWindow { get; init; }

    /// <summary>
    /// The calendar time the window spans for the stream: from its first segment of the window to now, at most the window. Zero when
    /// nothing was written. The rate of a camera in Events only is over this (<see cref="SpaceBudgets.RateSpan"/>).
    /// </summary>
    public TimeSpan SpanWindow { get; init; }

    /// <summary>
    /// The time the stream's segments of the window cover, the gaps between them left out: the time it recorded. The rate of a camera
    /// that records always is over this (<see cref="SpaceBudgets.RateSpan"/>). Zero when nothing was written; a camera with less than
    /// an hour of it is "estimating".
    /// </summary>
    public TimeSpan CoveredWindow { get; init; }

    /// <summary>The start of the oldest footage of the stream.</summary>
    public DateTimeOffset? OldestUtc { get; init; }

    /// <summary>The end of the newest footage of the stream.</summary>
    public DateTimeOffset? NewestEndUtc { get; init; }

    /// <summary>
    /// The bytes of the stream that overlap a counted event, when the caller measured them; null lets the planner
    /// count them from the segments it is shown.
    /// </summary>
    public long? EventBytes { get; init; }

    /// <summary>
    /// What the stream writes now as the media core's meter reads it, in bytes per day; null when it is not receiving or not measured.
    /// The estimate of a camera with less than <see cref="SpaceBudgets.MinimumData"/> of footage, marked provisional, until that hour
    /// replaces it. Never a weight in the sharing: the budgets are the same with it or without it.
    /// </summary>
    public double? LiveBytesPerDay { get; init; }
}

/// <summary>
/// The space one stream is given, and what follows from it. <paramref name="Settled"/> is true for a stream whose
/// budget is only what it holds now: it takes part in no sharing (its camera is switched off, or it wrote nothing
/// within <see cref="SpaceBudgets.WritingWindow"/>, a day). <paramref name="BytesPerDay"/> and <paramref name="EstimatedDays"/> come from the
/// stream's live bitrate, marked <see cref="Provisional"/>, while the camera has less than an hour of data; they are null for a settled
/// stream, and for one with neither an hour of data nor a live bitrate ("estimating").
/// </summary>
public sealed record StreamBudget(string CameraId, StreamRole Stream)
{
    public required long BudgetBytes { get; init; }

    public required long UsedBytes { get; init; }

    public bool Settled { get; init; }

    /// <summary>The stream's camera was removed: its footage has no budget and goes first when space is needed.</summary>
    public bool Removed { get; init; }

    public double? BytesPerDay { get; init; }

    /// <summary>
    /// True while <see cref="BytesPerDay"/> and <see cref="EstimatedDays"/> come from the stream's live bitrate
    /// (<see cref="StreamFigure.LiveBytesPerDay"/>), the camera having less than an hour of footage: an early estimate.
    /// Written only when true, so a plan made with no live bitrate reads as it did before the flag (the recorded golden plans).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Provisional { get; init; }

    /// <summary>The budget divided by the measured daily rate: how many days of footage the budget holds.</summary>
    public double? EstimatedDays { get; init; }

    public DateTimeOffset? OldestUtc { get; init; }

    public DateTimeOffset? NewestEndUtc { get; init; }

    /// <summary>
    /// The part of <see cref="BytesPerDay"/> that is event footage (any counted event's, whatever the mode), measured by the executor over
    /// the last week (<see cref="SpaceBudgets.RateWindow"/>); null when not measured. What keeping event footage costs the stream's regular footage, which the settings page
    /// works out for any mode before it is saved.
    /// </summary>
    public double? EventBytesPerDay { get; init; }

    /// <summary>
    /// The event footage the stream keeps now as its camera's event mode counts it: in fixed days the covered footage younger
    /// than its days, in a share the newest covered footage within the stream's share. Null when the mode keeps none of the stream's (off,
    /// a quality without it, a removed camera); zero when it would but there is none.
    /// </summary>
    public long? EventUsedBytes { get; init; }

    /// <summary>The start of the oldest of the event footage in <see cref="EventUsedBytes"/>; null when there is none.</summary>
    public DateTimeOffset? EventOldestUtc { get; init; }

    /// <summary>
    /// The start of the oldest continuous footage: of no counted event, not locked, not held. Older event footage outlives it, so
    /// <see cref="OldestUtc"/> does not say it. Null when there is none.
    /// </summary>
    public DateTimeOffset? ContinuousOldestUtc { get; init; }
}

/// <summary>The budgets of every stream, ordered by camera id and then main before sub.</summary>
public sealed record SpaceBudgetResult(IReadOnlyList<StreamBudget> Streams)
{
    private Dictionary<(string, StreamRole), StreamBudget>? _lookup;

    public StreamBudget? Find(string cameraId, StreamRole stream)
    {
        _lookup ??= Streams.ToDictionary(budget => (budget.CameraId, budget.Stream));
        return _lookup.GetValueOrDefault((cameraId, stream));
    }
}

/// <summary>
/// The space strategy's sharing of the limit, a pure function of the figures.
/// <para>
/// A camera that was <b>removed</b> (not in <see cref="RetentionPolicy.ConfiguredCameras"/>) has no budget: its footage goes first
/// when space is needed, oldest first, and only as much as the limit needs.
/// A stream is <b>settled</b> when its camera is not recording or it wrote nothing in the last day: its
/// budget is what it holds, so it is never over budget and only shrinks by the cap on age or by the last-resort
/// order. What the settled streams hold is taken off the limit. The rest, the pool, is shared between the cameras
/// that write, in proportion to each camera's measured bytes per day (main and sub together, over the last
/// week). A camera with less than an hour of data has no measured rate and weighs the mean of the cameras that
/// have one, or the same as the others when none does; its estimate is from its live bitrate, provisional, which never weighs. A camera's share goes to its main stream by its
/// <c>high_quality_share</c> and the rest to its sub stream; a camera that writes only one of them gives that one
/// the whole share.
/// </para>
/// </summary>
public static class SpaceBudgets
{
    /// <summary>
    /// The window the rates are measured over: a week. Over a day, a camera whose last day was quieter than the
    /// footage it holds (a variable bitrate at night, less motion) got a share too small for its kept days, and the cameras kept
    /// different days; over a week the shares, and with them the days, come out even. A stream with less footage uses what it has.
    /// </summary>
    public static readonly TimeSpan RateWindow = TimeSpan.FromDays(7);

    /// <summary>
    /// A stream that wrote nothing within this is settled: it keeps what it holds. A day, as before the rates moved to a week
    ///: whether a camera is writing is about now, not about its rate, and a camera that went down is not handed a
    /// falling share of the week that would take its footage hour by hour while it is down.
    /// </summary>
    public static readonly TimeSpan WritingWindow = TimeSpan.FromDays(1);

    /// <summary>A camera with less than this of data has no measured rate yet.</summary>
    public static readonly TimeSpan MinimumData = TimeSpan.FromHours(1);

    /// <summary>
    /// The time a stream's bytes of the window are spread over to give its rate (PR 542, owner's decision of 2026-11-29 to
    /// measure over a week). A camera that records always writes at its rate whenever it records, so its rate is over the time its
    /// footage covers: a camera that was down part of the week, or keeps an old locked clip or old event footage (share mode keeps
    /// events longer than regular footage), counts that footage's bytes and its time alike, and is neither measured small nor
    /// trimmed for it. Measured over the calendar it would read four sevenths of its rate after three days down, and the old clip would
    /// stretch its span to the week, its share shrinking with each pass. A camera in Events only keeps its event clips with gaps
    /// between them on purpose: what it keeps a day is its bytes over the calendar days, and over the time its clips cover it would be
    /// handed many times its need.
    /// </summary>
    public static TimeSpan RateSpan(StreamFigure figure, CameraRetention camera)
    {
        ArgumentNullException.ThrowIfNull(figure);
        ArgumentNullException.ThrowIfNull(camera);
        return IsEventsOnly(camera) ? figure.SpanWindow : figure.CoveredWindow;
    }

    /// <summary>
    /// The time a stream's event bytes of the window are spread over. While its continuous footage reaches back through the window
    /// (<paramref name="continuousOldest"/>), the time of its rate, so that days the camera was down do not lower it. Once the older
    /// continuous footage of the window is deleted, the calendar time: the events left behind would otherwise read as the camera
    /// recording events alone.
    /// </summary>
    public static TimeSpan EventRateSpan(StreamFigure figure, CameraRetention camera, DateTimeOffset? continuousOldest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(figure);
        bool whole = continuousOldest is { } oldest && (oldest <= WindowStart(camera, now) || oldest == figure.OldestUtc);
        return whole ? RateSpan(figure, camera) : figure.SpanWindow;
    }

    /// <summary>
    /// The start of a stream's window at <paramref name="now"/>: a week back, or for a camera in Events only its switch to it when that is
    /// later, so that the continuous footage it recorded before (which keeps its retention) does not hand it a continuous share for the
    /// rest of the week.
    /// </summary>
    public static DateTimeOffset WindowStart(CameraRetention camera, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(camera);
        DateTimeOffset week = now - RateWindow;
        return IsEventsOnly(camera) && camera.EventsOnlySince is { } since && since > week ? (since < now ? since : now) : week;
    }

    /// <summary>
    /// Whether the camera is set to Events only: its hold, or its switch time. The executor turns every hold off until the kept events
    /// reach it after a start, so that the hold cuts no event footage, and keeps the switch time: the camera is still in Events only.
    /// </summary>
    private static bool IsEventsOnly(CameraRetention camera) => camera.EventsOnlyHold is not null || camera.EventsOnlySince is not null;

    /// <summary>The retention a camera follows: its own, or the global one as for a camera the policy does not list.</summary>
    private static CameraRetention SettingsOf(RetentionPolicy policy, string camera) =>
        policy.Cameras.TryGetValue(camera, out CameraRetention? own) && own is not null ? own : EventFootageRules.Unconfigured(policy.Global);

    /// <param name="figures">One entry per stream that has footage; a repeated stream is a mistake of the caller and the last wins.</param>
    /// <param name="policy">The shares, and the cameras that record.</param>
    /// <param name="limitBytes">The effective limit in bytes.</param>
    /// <param name="now">When the figures were measured: a stream whose newest footage ended a day before it is settled.</param>
    public static SpaceBudgetResult Compute(IReadOnlyList<StreamFigure> figures, RetentionPolicy policy, long limitBytes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(policy);

        var latest = new Dictionary<(string, StreamRole), StreamFigure>();
        foreach (StreamFigure figure in figures)
        {
            latest[(figure.CameraId, figure.Stream)] = figure;
        }

        StreamFigure[] ordered = [.. latest.Values.OrderBy(figure => figure.CameraId, StringComparer.Ordinal).ThenBy(figure => figure.Stream)];
        var cameras = new List<Camera>();
        foreach (IGrouping<string, StreamFigure> group in ordered.GroupBy(figure => figure.CameraId, StringComparer.Ordinal))
        {
            bool recording = policy.RecordingCameras is null || policy.RecordingCameras.Contains(group.Key);
            bool removed = policy.ConfiguredCameras is not null && !policy.ConfiguredCameras.Contains(group.Key);
            cameras.Add(new Camera(group.Key, [.. group], recording && !removed, removed, now, SettingsOf(policy, group.Key)));
        }

        // What the settled streams hold is theirs; the pool is the rest.
        decimal settled = 0;
        var writing = new List<Camera>();
        foreach (Camera camera in cameras)
        {
            camera.Prepare();
            settled += camera.SettledBytes;
            if (camera.IsWriting)
            {
                writing.Add(camera);
            }
        }

        decimal pool = Math.Max(0, (decimal)limitBytes - settled);
        Dictionary<string, (decimal Main, decimal Sub)> allocations = Allocate(writing, policy, pool);

        var result = new List<StreamBudget>(ordered.Length);
        foreach (Camera camera in cameras)
        {
            (decimal main, decimal sub) = allocations.GetValueOrDefault(camera.Id);
            camera.Budgets(main, sub, result);
        }

        return new SpaceBudgetResult(result);
    }

    /// <summary>Whether the stream wrote within the last day before <paramref name="now"/>; one that did not is settled.</summary>
    public static bool Writes(StreamFigure figure, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(figure);
        return figure.BytesWindow > 0 && figure.NewestEndUtc is { } newest && newest > now - WritingWindow;
    }

    /// <summary>
    /// The streams with each provisional one's event part (<see cref="StreamBudget.EventBytesPerDay"/>) taken from the cameras measured
    /// for an hour or more: the mean of their event parts, as a fraction of their rate, for the same quality, times its live rate. An
    /// hour or two of a new camera rarely holds an event, so its own part says little yet. With no measured stream of its quality it keeps
    /// its own.
    /// </summary>
    public static IReadOnlyList<StreamBudget> WithProvisionalEventRates(IReadOnlyList<StreamBudget> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        double? Fraction(StreamRole role)
        {
            double[] parts =
            [
                .. streams
                    .Where(budget => budget.Stream == role && !budget.Provisional && !budget.Settled && budget.BytesPerDay is > 0 && budget.EventBytesPerDay is not null)
                    .Select(budget => Math.Clamp(budget.EventBytesPerDay!.Value / budget.BytesPerDay!.Value, 0, 1)),
            ];
            return parts.Length > 0 ? parts.Average() : null;
        }

        (double? main, double? sub) = (Fraction(StreamRole.Main), Fraction(StreamRole.Sub));
        return
        [
            .. streams.Select(budget => budget.Provisional && budget.BytesPerDay is { } perDay && (budget.Stream == StreamRole.Main ? main : sub) is { } part
                ? budget with { EventBytesPerDay = perDay * part }
                : budget),
        ];
    }

    /// <summary>
    /// A stream's rate and the days its budget holds at it: the rate measured over its <see cref="RateSpan"/> once its camera has
    /// <see cref="MinimumData"/> of footage (<paramref name="measured"/>); before that its live bitrate, marked provisional; else none.
    /// The days strategy reports the same rule, with no budget.
    /// </summary>
    public static (double? PerDay, double? Days, bool Provisional) Rate(double? measured, StreamFigure figure, long budget)
    {
        ArgumentNullException.ThrowIfNull(figure);
        bool provisional = measured is null && figure.LiveBytesPerDay is { } live && double.IsFinite(live) && live > 0;
        double? perDay = provisional ? figure.LiveBytesPerDay : measured;
        return (perDay, perDay is > 0 ? budget / perDay : null, provisional);
    }

    /// <summary>The share of a camera's space that is the main stream's, as a fraction.</summary>
    internal static double ShareOf(CameraRetention settings) =>
        Math.Clamp(settings.HighQualityShare, RetentionLimits.MinHighQualityShare, RetentionLimits.MaxHighQualityShare) / 100.0;

    /// <summary>
    /// Divides the pool. Every writing camera has a want per day of low-quality history: with a time split
    /// the main stream's bytes per day times its share (the main stream is kept for that part of the days) plus the sub
    /// stream's; with a space split the sub stream's bytes per day over the sub stream's part of the space. A camera that
    /// writes one stream wants that stream's bytes per day. Under equal time every camera gets <c>T</c> days of low
    /// quality with <c>T = pool / sum of the wants</c> (each camera's need is a straight line in <c>T</c>, so this is the
    /// exact answer for any mix of splits, and no search is needed); under equal space every camera gets
    /// <c>pool / n</c> bytes. Budgets are rounded down in decimals, and a stray byte over the pool is taken back.
    /// </summary>
    private static Dictionary<string, (decimal Main, decimal Sub)> Allocate(List<Camera> writing, RetentionPolicy policy, decimal pool)
    {
        var result = new Dictionary<string, (decimal Main, decimal Sub)>(StringComparer.Ordinal);
        if (writing.Count == 0)
        {
            return result;
        }

        // A camera with no measured rate yet counts the mean of the others, stream by stream; with none known, the same rate for all.
        double[] knownMain = [.. writing.Where(camera => camera.HasRate && camera.HasMain).Select(camera => camera.MainPerDay)];
        double[] knownSub = [.. writing.Where(camera => camera.HasRate && camera.HasSub).Select(camera => camera.SubPerDay)];
        double meanMain = knownMain.Length > 0 ? knownMain.Average() : (knownSub.Length > 0 ? knownSub.Average() : 1);
        double meanSub = knownSub.Length > 0 ? knownSub.Average() : meanMain;

        var wants = new List<(Camera Camera, decimal Main, decimal Sub)>(writing.Count);
        foreach (Camera camera in writing)
        {
            CameraRetention settings = SettingsOf(policy, camera.Id);
            double main = camera.HasMain ? (camera.HasRate ? camera.MainPerDay : meanMain) : 0;
            double sub = camera.HasSub ? (camera.HasRate ? camera.SubPerDay : meanSub) : 0;
            double share = ShareOf(settings);
            (double mainWant, double subWant) = (camera.HasMain, camera.HasSub, settings.QualitySplit) switch
            {
                (true, true, QualitySplit.Time) => (main * share, sub),
                (true, true, _) => (sub * share / (1 - share), sub),
                _ => (main, sub),
            };
            wants.Add((camera, (decimal)mainWant, (decimal)subWant));
        }

        decimal sum = wants.Sum(want => want.Main + want.Sub);
        if (sum <= 0 || pool <= 0)
        {
            foreach ((Camera camera, _, _) in wants)
            {
                result[camera.Id] = (0, 0);
            }

            return result;
        }

        decimal perDay = pool / sum;
        decimal each = pool / wants.Count;
        var slots = new List<(string Id, bool IsMain, decimal Bytes)>(wants.Count * 2);
        foreach ((Camera camera, decimal main, decimal sub) in wants)
        {
            decimal cost = main + sub;
            decimal scale = policy.CameraSharing == CameraSharing.EqualSpace ? (cost > 0 ? each / cost : 0) : perDay;
            slots.Add((camera.Id, true, Math.Floor(main * scale)));
            slots.Add((camera.Id, false, Math.Floor(sub * scale)));
        }

        // Rounding in decimals can leave the sum a byte or so over the pool: never hand out more than there is.
        decimal excess = slots.Sum(slot => slot.Bytes) - pool;
        while (excess > 0)
        {
            int largest = 0;
            for (int index = 1; index < slots.Count; index++)
            {
                if (slots[index].Bytes > slots[largest].Bytes)
                {
                    largest = index;
                }
            }

            decimal take = Math.Min(excess, slots[largest].Bytes);
            slots[largest] = (slots[largest].Id, slots[largest].IsMain, slots[largest].Bytes - take);
            excess -= take;
        }

        foreach ((Camera camera, _, _) in wants)
        {
            result[camera.Id] = (
                slots.First(slot => slot.Id == camera.Id && slot.IsMain).Bytes,
                slots.First(slot => slot.Id == camera.Id && !slot.IsMain).Bytes);
        }

        return result;
    }

    private sealed class Camera(string id, StreamFigure[] streams, bool recording, bool removed, DateTimeOffset now, CameraRetention settings)
    {
        private StreamFigure? _main;
        private StreamFigure? _sub;

        public string Id { get; } = id;

        public bool IsWriting { get; private set; }

        public bool HasRate { get; private set; }

        public bool HasMain => _main is not null;

        public bool HasSub => _sub is not null;

        public double MainPerDay => _main is { } main && HasRate ? PerDay(main) : 0;

        public double SubPerDay => _sub is { } sub && HasRate ? PerDay(sub) : 0;

        private TimeSpan Span { get; set; }

        public decimal SettledBytes { get; private set; }

        public void Prepare()
        {
            decimal settled = 0;
            foreach (StreamFigure stream in streams)
            {
                if (IsActive(stream))
                {
                    Span = RateSpan(stream, settings) > Span ? RateSpan(stream, settings) : Span;
                    IsWriting = true;
                    if (stream.Stream == StreamRole.Main)
                    {
                        _main = stream;
                    }
                    else
                    {
                        _sub = stream;
                    }
                }
                else if (!removed)
                {
                    settled += Math.Max(0, stream.UsedBytes);
                }
            }

            SettledBytes = settled;
            HasRate = IsWriting && Span >= MinimumData;
        }

        /// <summary>
        /// A stream's bytes per day over its own <see cref="RateSpan"/>: a main stream that keeps three days beside a sub stream of ten
        /// has three days of bytes in the week, over three days, not the sub stream's seven. One with less than an hour of its own (just
        /// added) takes the camera's.
        /// </summary>
        private double PerDay(StreamFigure stream) =>
            stream.BytesWindow / (RateSpan(stream, settings) >= MinimumData ? RateSpan(stream, settings) : Span).TotalDays;

        public void Budgets(decimal mainBudget, decimal subBudget, List<StreamBudget> into)
        {
            foreach (StreamFigure stream in streams)
            {
                if (removed)
                {
                    // A removed camera's footage has no budget: it goes first when space is needed, oldest first.
                    into.Add(new StreamBudget(Id, stream.Stream)
                    {
                        BudgetBytes = 0,
                        UsedBytes = Math.Max(0, stream.UsedBytes),
                        Removed = true,
                        OldestUtc = stream.OldestUtc,
                        NewestEndUtc = stream.NewestEndUtc,
                    });
                    continue;
                }

                if (!IsActive(stream))
                {
                    into.Add(new StreamBudget(Id, stream.Stream)
                    {
                        BudgetBytes = Math.Max(0, stream.UsedBytes),
                        UsedBytes = Math.Max(0, stream.UsedBytes),
                        Settled = true,
                        OldestUtc = stream.OldestUtc,
                        NewestEndUtc = stream.NewestEndUtc,
                    });
                    continue;
                }

                decimal share = stream.Stream == StreamRole.Main ? mainBudget : subBudget;
                long budget = (long)Math.Min(long.MaxValue, Math.Floor(share));
                (double? perDay, double? days, bool provisional) = Rate(HasRate ? PerDay(stream) : null, stream, budget);
                into.Add(new StreamBudget(Id, stream.Stream)
                {
                    BudgetBytes = budget,
                    UsedBytes = Math.Max(0, stream.UsedBytes),
                    BytesPerDay = perDay,
                    EstimatedDays = days,
                    Provisional = provisional,
                    OldestUtc = stream.OldestUtc,
                    NewestEndUtc = stream.NewestEndUtc,
                });
            }
        }

        private bool IsActive(StreamFigure stream) => recording && Writes(stream, now);
    }
}
