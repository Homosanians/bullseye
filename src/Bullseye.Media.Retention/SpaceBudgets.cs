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

    /// <summary>The bytes of the segments that ended in the last 24 hours.</summary>
    public long Bytes24h { get; init; }

    /// <summary>
    /// How long the stream has been written within those 24 hours: the time from its first segment of the window to now,
    /// at most 24 hours. Zero when nothing was written.
    /// <para>
    /// This is a span, not the time the camera was recording: a camera that was off for most of the day and came back an hour
    /// ago has footage from the morning too, so its span is the whole day and its rate (bytes over span) is low. The rate rises
    /// as the day rolls on, and the held rates are measured again every hour, so the camera's share is a little small until then.
    /// A camera with no footage in the window has no span and is "estimating".
    /// </para>
    /// </summary>
    public TimeSpan Span24h { get; init; }

    /// <summary>The start of the oldest footage of the stream.</summary>
    public DateTimeOffset? OldestUtc { get; init; }

    /// <summary>The end of the newest footage of the stream.</summary>
    public DateTimeOffset? NewestEndUtc { get; init; }

    /// <summary>
    /// The bytes of the stream that overlap a counted event, when the caller measured them; null lets the planner
    /// count them from the segments it is shown.
    /// </summary>
    public long? EventBytes { get; init; }
}

/// <summary>
/// The space one stream is given, and what follows from it. <paramref name="Settled"/> is true for a stream whose
/// budget is only what it holds now: it takes part in no sharing (its camera is switched off, or it wrote nothing
/// in the last 24 hours). <paramref name="BytesPerDay"/> and <paramref name="EstimatedDays"/> are null while the
/// camera has less than an hour of data ("estimating") and for a settled stream.
/// </summary>
public sealed record StreamBudget(string CameraId, StreamRole Stream)
{
    public required long BudgetBytes { get; init; }

    public required long UsedBytes { get; init; }

    public bool Settled { get; init; }

    public double? BytesPerDay { get; init; }

    /// <summary>The budget divided by the measured daily rate: how many days of footage the budget holds.</summary>
    public double? EstimatedDays { get; init; }

    public DateTimeOffset? OldestUtc { get; init; }

    public DateTimeOffset? NewestEndUtc { get; init; }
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
/// A stream is <b>settled</b> when its camera is not recording or it wrote nothing in the last 24 hours: its
/// budget is what it holds, so it is never over budget and only shrinks by the cap on age or by the last-resort
/// order. What the settled streams hold is taken off the limit. The rest, the pool, is shared between the cameras
/// that write, in proportion to each camera's measured bytes per day (main and sub together, over the last 24
/// hours). A camera with less than an hour of data has no measured rate and weighs the mean of the cameras that
/// have one, or the same as the others when none does. A camera's share goes to its main stream by its
/// <c>high_quality_share</c> and the rest to its sub stream; a camera that writes only one of them gives that one
/// the whole share.
/// </para>
/// </summary>
public static class SpaceBudgets
{
    /// <summary>The window the rates are measured over.</summary>
    public static readonly TimeSpan RateWindow = TimeSpan.FromHours(24);

    /// <summary>A camera with less than this of data has no measured rate yet.</summary>
    public static readonly TimeSpan MinimumData = TimeSpan.FromHours(1);

    /// <param name="figures">One entry per stream that has footage; a repeated stream is a mistake of the caller and the last wins.</param>
    /// <param name="policy">The shares, and the cameras that record.</param>
    /// <param name="limitBytes">The effective limit in bytes.</param>
    public static SpaceBudgetResult Compute(IReadOnlyList<StreamFigure> figures, RetentionPolicy policy, long limitBytes)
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
            cameras.Add(new Camera(group.Key, [.. group], recording));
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
        double[] known = [.. writing.Where(camera => camera.HasRate).Select(camera => camera.BytesPerDay)];
        double mean = known.Length > 0 ? known.Average() : 1;
        double total = writing.Sum(camera => camera.HasRate ? camera.BytesPerDay : mean);

        var result = new List<StreamBudget>(ordered.Length);
        foreach (Camera camera in cameras)
        {
            double weight = camera.IsWriting ? (camera.HasRate ? camera.BytesPerDay : mean) : 0;
            decimal share = camera.IsWriting && total > 0 ? pool * (decimal)(weight / total) : 0;
            CameraRetention settings = policy.Cameras.TryGetValue(camera.Id, out CameraRetention? own) && own is not null ? own : policy.Global;
            camera.Budgets(share, ShareOf(settings), result);
        }

        return new SpaceBudgetResult(result);
    }

    /// <summary>The share of a camera's space that is the main stream's, as a fraction.</summary>
    internal static double ShareOf(CameraRetention settings) =>
        Math.Clamp(settings.HighQualityShare, RetentionLimits.MinHighQualityShare, RetentionLimits.MaxHighQualityShare) / 100.0;

    private sealed class Camera(string id, StreamFigure[] streams, bool recording)
    {
        private StreamFigure? _main;
        private StreamFigure? _sub;

        public string Id { get; } = id;

        public bool IsWriting { get; private set; }

        public bool HasRate { get; private set; }

        public double BytesPerDay { get; private set; }

        private TimeSpan Span { get; set; }

        public decimal SettledBytes { get; private set; }

        public void Prepare()
        {
            decimal settled = 0;
            long written = 0;
            foreach (StreamFigure stream in streams)
            {
                if (IsActive(stream))
                {
                    written += stream.Bytes24h;
                    Span = stream.Span24h > Span ? stream.Span24h : Span;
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
                else
                {
                    settled += Math.Max(0, stream.UsedBytes);
                }
            }

            SettledBytes = settled;
            if (IsWriting && Span >= MinimumData)
            {
                HasRate = true;
                BytesPerDay = written / Span.TotalDays;
            }
        }

        public void Budgets(decimal camera, double mainShare, List<StreamBudget> into)
        {
            foreach (StreamFigure stream in streams)
            {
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

                decimal share = (_main, _sub) switch
                {
                    (not null, not null) => stream.Stream == StreamRole.Main ? camera * (decimal)mainShare : camera - (camera * (decimal)mainShare),
                    _ => camera,
                };
                long budget = (long)Math.Min(long.MaxValue, Math.Floor(share));
                double? perDay = HasRate ? stream.Bytes24h / Span.TotalDays : null;
                double? days = perDay is > 0 ? budget / perDay : null;
                into.Add(new StreamBudget(Id, stream.Stream)
                {
                    BudgetBytes = budget,
                    UsedBytes = Math.Max(0, stream.UsedBytes),
                    BytesPerDay = perDay,
                    EstimatedDays = days,
                    OldestUtc = stream.OldestUtc,
                    NewestEndUtc = stream.NewestEndUtc,
                });
            }
        }

        private bool IsActive(StreamFigure stream) => recording && stream.Bytes24h > 0;
    }
}
