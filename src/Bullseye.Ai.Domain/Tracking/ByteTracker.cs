using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Tracking;

/// <summary>Where a track is in its life. <see cref="Tentative"/> is internal: a track is first reported when confirmed.</summary>
public enum TrackPhase
{
    Tentative,
    Confirmed,
    Updated,
    Lost,
    Ended,
}

/// <summary>
/// What a step did with one detection: fed a track in the first pass (<see cref="MatchedHigh"/>, at or over the high score) or
/// the second (<see cref="MatchedLow"/>, under it: it can only extend a confirmed track), started a track, or was left: a high
/// one under the new-track score (<see cref="UnderNewTrack"/>), a low one nothing took (<see cref="UnmatchedLow"/>), or one
/// under the low score (<see cref="BelowFloor"/>).
/// </summary>
public enum Association
{
    MatchedHigh,
    MatchedLow,
    Started,
    UnderNewTrack,
    UnmatchedLow,
    BelowFloor,
}

/// <summary>One change of a track at one step. <see cref="Matched"/> says whether a detection fed it at that step.</summary>
public sealed record TrackUpdate(
    long Number,
    TrackPhase Phase,
    string Label,
    string? SubLabel,
    Box Box,
    float Score,
    float MaxScore,
    DateTimeOffset Start,
    DateTimeOffset At,
    bool Matched);

/// <summary>
/// ByteTrack (Zhang et al., 2022), written from the paper: high-score detections are matched to the tracks first,
/// then low-score ones rescue the tracks left over; only a high-score detection above the new-track threshold starts a
/// track. A constant-velocity Kalman filter predicts each box. Everything is by time, never by a count of frames, and a
/// track only ever matches a detection of its own label. One tracker serves one camera; it is not thread-safe.
/// </summary>
public sealed class ByteTracker
{
    private const float NoMatch = 2f;
    private const float MinScoreFloor = 0.3f;
    private const float MinScoreCeiling = 0.85f;

    /// <summary>A track unseen this long is removed, unless the options say otherwise.</summary>
    public static readonly TimeSpan DefaultRemoveAfter = TimeSpan.FromSeconds(3);

    private readonly Options _options;
    private readonly Func<long> _nextTrackNumber;
    private readonly ShadowConfirmCounts? _shadow;
    private readonly TimeSpan _lostAfter;
    private readonly TimeSpan _removeAfter;
    private readonly List<Track> _tracks = [];
    private readonly List<Track> _rowTracks = [];
    private readonly List<int> _highDetections = [];
    private readonly List<int> _lowDetections = [];
    private readonly List<(int Row, int Column)> _pairs = [];
    private readonly List<int> _leftHigh = [];
    private readonly HashSet<int> _taken = [];
    private float[,] _cost = new float[8, 8];

    // What the last step did with each of its detections, and the number of the track each fed (0: none, or not yet confirmed).
    // Reused, grown only: a step allocates nothing for them.
    private Association[] _outcomes = new Association[8];
    private long[] _outcomeTracks = new long[8];

    /// <param name="shadow">
    /// Where to count what confirming at hit 2 would have done (see <see cref="ShadowConfirmCounts"/>); null counts nothing. It never
    /// changes a decision of the tracker.
    /// </param>
    public ByteTracker(Options options, Func<long> nextTrackNumber, ShadowConfirmCounts? shadow = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(nextTrackNumber);
        Validate(options);
        _options = options;
        _nextTrackNumber = nextTrackNumber;
        _shadow = options.ConfirmHits > ShadowConfirmCounts.Hits ? shadow : null;
        _lostAfter = options.LostAfter ?? TimeSpan.FromSeconds(1.5);
        _removeAfter = options.RemoveAfter ?? DefaultRemoveAfter;
    }

    private static void Validate(Options o)
    {
        static void Require(bool ok, string name, object? value)
        {
            if (!ok)
            {
                throw new ArgumentOutOfRangeException(name, value, "The tracker option is out of range.");
            }
        }

        TimeSpan lost = o.LostAfter ?? TimeSpan.FromSeconds(1.5);
        TimeSpan remove = o.RemoveAfter ?? DefaultRemoveAfter;
        Require(o.Low > 0f && o.Low <= 1f, nameof(o.Low), o.Low);
        Require(o.High >= o.Low && o.High <= 1f, nameof(o.High), o.High);
        Require(o.NewTrack >= 0f && o.NewTrack <= 1f, nameof(o.NewTrack), o.NewTrack);
        Require(o.MatchIoU > 0f && o.MatchIoU <= 1f, nameof(o.MatchIoU), o.MatchIoU);
        Require(o.ConfirmHits >= 1, nameof(o.ConfirmHits), o.ConfirmHits);
        Require(lost > TimeSpan.Zero, nameof(o.LostAfter), o.LostAfter);
        Require(remove >= lost, nameof(o.RemoveAfter), o.RemoveAfter);
    }

    /// <summary>
    /// Whether the last <see cref="Step"/> took the detection at <paramref name="index"/>: it fed a track or started one. Read only: the
    /// pipeline hands what was not taken to the weak tracker (F7).
    /// </summary>
    public bool Took(int index) => _taken.Contains(index);

    /// <summary>What the last <see cref="Step"/> did with the detection at <paramref name="index"/>. Read only: the pipeline's trace reads it.</summary>
    public Association Outcome(int index) => _outcomes[index];

    /// <summary>The number of the track the detection at <paramref name="index"/> fed or started at the last step: 0 when none, or when that track is not confirmed yet.</summary>
    public long TrackOf(int index) => _outcomeTracks[index];

    /// <summary>One step at <paramref name="at"/>; returns every track changed by it.</summary>
    public IReadOnlyList<TrackUpdate> Step(DateTimeOffset at, IReadOnlyList<Detection.Detection> detections)
    {
        ArgumentNullException.ThrowIfNull(detections);
        List<TrackUpdate>? changes = null;
        _taken.Clear();

        foreach (Track track in _tracks)
        {
            track.Kalman.Predict(at);
            track.MatchedNow = false;
        }

        if (_outcomes.Length < detections.Count)
        {
            _outcomes = new Association[Math.Max(detections.Count, _outcomes.Length * 2)];
            _outcomeTracks = new long[_outcomes.Length];
        }

        _highDetections.Clear();
        _lowDetections.Clear();
        for (int i = 0; i < detections.Count; i++)
        {
            float score = detections[i].Score;
            _outcomeTracks[i] = 0;
            if (score >= _options.High)
            {
                _highDetections.Add(i);
                _outcomes[i] = Association.UnderNewTrack;
            }
            else if (score >= _options.Low)
            {
                _lowDetections.Add(i);
                _outcomes[i] = Association.UnmatchedLow;
            }
            else
            {
                _outcomes[i] = Association.BelowFloor;
            }
        }

        // First association: every live track (a lost one too) against the high-score detections.
        _rowTracks.Clear();
        _rowTracks.AddRange(_tracks);
        Associate(_rowTracks, _highDetections, detections, at, ref changes);

        // Second association: the confirmed tracks still unmatched (a lost or unconfirmed one is not tried again,
        // as in the paper) against the low-score ones.
        _rowTracks.Clear();
        foreach (Track track in _tracks)
        {
            if (!track.MatchedNow && track.IsConfirmed && !track.IsLost)
            {
                _rowTracks.Add(track);
            }
        }

        Associate(_rowTracks, _lowDetections, detections, at, ref changes);

        // A new track starts only from a high-score detection that is above the new-track threshold.
        foreach (int index in _leftHigh)
        {
            Detection.Detection detection = detections[index];
            if (detection.Score >= _options.NewTrack)
            {
                _taken.Add(index);
                var track = new Track(detection, at);
                _tracks.Add(track);
                track.MatchedNow = true;
                if (track.Hits >= _options.ConfirmHits)
                {
                    Confirm(track, at, ref changes);
                }

                _outcomes[index] = Association.Started;
                _outcomeTracks[index] = track.Number;
            }
        }

        // What nothing fed: tentative tracks go at once, confirmed ones are lost, then ended, by time.
        int kept = 0;
        for (int i = 0; i < _tracks.Count; i++)
        {
            Track track = _tracks[i];
            if (!track.MatchedNow)
            {
                TimeSpan unseen = at - track.LastSeen;
                if (!track.IsConfirmed)
                {
                    if (track.ShadowAt is not null)
                    {
                        _shadow!.AddRescued();
                    }

                    continue;
                }

                if (unseen >= _removeAfter)
                {
                    (changes ??= []).Add(Report(track, TrackPhase.Ended, track.LastBox, at, matched: false));
                    continue;
                }

                if (unseen >= _lostAfter && !track.IsLost)
                {
                    track.IsLost = true;
                    (changes ??= []).Add(Report(track, TrackPhase.Lost, track.LastBox, at, matched: false));
                }
            }

            _tracks[kept++] = track;
        }

        _tracks.RemoveRange(kept, _tracks.Count - kept);
        return changes ?? (IReadOnlyList<TrackUpdate>)Array.Empty<TrackUpdate>();
    }

    /// <summary>
    /// Moves every live box, tentative and lost ones too, by the image motion of the camera's own move (1k D4), so the
    /// next step matches each detection to the track it was. The speeds stay.
    /// </summary>
    public void Shift(float dx, float dy, float scale)
    {
        if (dx == 0f && dy == 0f && scale == 1f)
        {
            return;
        }

        foreach (Track track in _tracks)
        {
            track.Kalman.Shift(dx, dy, scale);
            track.LastBox = track.LastBox.Shifted(dx, dy, scale);
        }
    }

    /// <summary>
    /// 1k D2: the Kalman estimate of the confirmed track numbered <paramref name="number"/> now (its box predicted to the last step, and
    /// its centre's speed), or false when no such track is live.
    /// </summary>
    public bool TryEstimate(long number, out Box box, out float vx, out float vy)
    {
        foreach (Track track in _tracks)
        {
            if (track.IsConfirmed && track.Number == number)
            {
                box = track.Kalman.Box;
                (vx, vy) = track.Kalman.Velocity;
                return true;
            }
        }

        box = default;
        vx = vy = 0f;
        return false;
    }

    /// <summary>Ends every live track (camera off, feed ended).</summary>
    public IReadOnlyList<TrackUpdate> EndAll(DateTimeOffset at)
    {
        List<TrackUpdate>? changes = null;
        foreach (Track track in _tracks)
        {
            if (track.IsConfirmed)
            {
                (changes ??= []).Add(Report(track, TrackPhase.Ended, track.LastBox, at, matched: false));
            }
            else if (track.ShadowAt is not null)
            {
                _shadow!.AddRescued();
            }
        }

        _tracks.Clear();
        return changes ?? (IReadOnlyList<TrackUpdate>)Array.Empty<TrackUpdate>();
    }

    // Matches the rows to the given detections by 1 - IoU, a pair of different labels never; the high pass also
    // leaves the detections nothing took in _leftHigh.
    private void Associate(List<Track> rows, List<int> columns, IReadOnlyList<Detection.Detection> detections, DateTimeOffset at, ref List<TrackUpdate>? changes)
    {
        bool highPass = ReferenceEquals(columns, _highDetections);
        if (highPass)
        {
            _leftHigh.Clear();
        }

        if (rows.Count == 0 || columns.Count == 0)
        {
            if (highPass)
            {
                _leftHigh.AddRange(columns);
            }

            return;
        }

        if (_cost.GetLength(0) < rows.Count || _cost.GetLength(1) < columns.Count)
        {
            _cost = new float[Math.Max(rows.Count, _cost.GetLength(0)), Math.Max(columns.Count, _cost.GetLength(1))];
        }

        for (int r = 0; r < rows.Count; r++)
        {
            Track track = rows[r];
            Box predicted = track.Kalman.Box;
            for (int c = 0; c < columns.Count; c++)
            {
                Detection.Detection detection = detections[columns[c]];
                _cost[r, c] = string.Equals(track.Label, detection.Label, StringComparison.Ordinal)
                    ? 1f - Box.IoU(predicted, detection.Box)
                    : NoMatch;
            }
        }

        Assignment.Solve(_cost, rows.Count, columns.Count, 1f - _options.MatchIoU, _pairs);

        foreach ((int row, int column) in _pairs)
        {
            Track track = rows[row];
            Detection.Detection detection = detections[columns[column]];
            _taken.Add(columns[column]);
            track.MatchedNow = true;
            Feed(track, detection, at, ref changes);
            _outcomes[columns[column]] = highPass ? Association.MatchedHigh : Association.MatchedLow;
            _outcomeTracks[columns[column]] = track.Number;
        }

        if (highPass)
        {
            for (int c = 0; c < columns.Count; c++)
            {
                bool taken = false;
                foreach ((_, int column) in _pairs)
                {
                    if (column == c)
                    {
                        taken = true;
                        break;
                    }
                }

                if (!taken)
                {
                    _leftHigh.Add(columns[c]);
                }
            }
        }
    }

    private void Feed(Track track, Detection.Detection detection, DateTimeOffset at, ref List<TrackUpdate>? changes)
    {
        track.Kalman.Update(detection.Box);
        track.Hits++;
        track.Score = detection.Score;
        track.MaxScore = Math.Max(track.MaxScore, detection.Score);
        track.SubLabel = detection.SubLabel;
        track.LastSeen = at;
        track.LastBox = detection.Box;
        if (!track.IsConfirmed)
        {
            // The shadow rule: a tentative track whose second hit is at or over the new-track score (min_score + 0.1) would be
            // confirmed now. Only noted: the decision below is the tracker's own.
            if (_shadow is not null && track.Hits == ShadowConfirmCounts.Hits && detection.Score >= _options.NewTrack)
            {
                track.ShadowAt = at;
            }

            if (track.Hits >= _options.ConfirmHits)
            {
                if (track.ShadowAt is DateTimeOffset shadowAt)
                {
                    _shadow!.AddEarly(at - shadowAt);
                }

                Confirm(track, at, ref changes);
            }

            return;
        }

        track.IsLost = false;
        (changes ??= []).Add(Report(track, TrackPhase.Updated, detection.Box, at, matched: true));
    }

    private void Confirm(Track track, DateTimeOffset at, ref List<TrackUpdate>? changes)
    {
        track.IsConfirmed = true;
        track.Number = _nextTrackNumber();
        (changes ??= []).Add(Report(track, TrackPhase.Confirmed, track.LastBox, at, matched: true));
    }

    private static TrackUpdate Report(Track track, TrackPhase phase, Box box, DateTimeOffset at, bool matched) =>
        new(track.Number, phase, track.Label, track.SubLabel, box, track.Score, track.MaxScore, track.Start, at, matched);

    private sealed class Track
    {
        public Track(Detection.Detection detection, DateTimeOffset at)
        {
            Kalman = new KalmanBox(detection.Box, at);
            Label = detection.Label;
            SubLabel = detection.SubLabel;
            Score = detection.Score;
            MaxScore = detection.Score;
            Start = at;
            LastSeen = at;
            LastBox = detection.Box;
            Hits = 1;
        }

        public KalmanBox Kalman { get; }

        public string Label { get; }

        public string? SubLabel { get; set; }

        public float Score { get; set; }

        public float MaxScore { get; set; }

        public DateTimeOffset Start { get; }

        public DateTimeOffset LastSeen { get; set; }

        public Box LastBox { get; set; }

        public int Hits { get; set; }

        public long Number { get; set; }

        public bool IsConfirmed { get; set; }

        public bool IsLost { get; set; }

        public bool MatchedNow { get; set; }

        /// <summary>When the shadow rule would have confirmed it (its second hit), while tentative; null when it would not.</summary>
        public DateTimeOffset? ShadowAt { get; set; }
    }

    /// <summary>The tracker's thresholds and timings.</summary>
    public sealed record Options(
        float High,
        float Low = 0.1f,
        float NewTrack = 0f,
        float MatchIoU = 0.2f,
        int ConfirmHits = 3,
        TimeSpan? LostAfter = null,
        TimeSpan? RemoveAfter = null)
    {
        /// <summary>D13: High = min_score; NewTrack = min(0.95, min_score + 0.1); Low = 0.1. min_score is 0.3 to 0.85.</summary>
        public static Options FromMinScore(float minScore)
        {
            if (float.IsNaN(minScore) || minScore < MinScoreFloor || minScore > MinScoreCeiling)
            {
                throw new ArgumentOutOfRangeException(nameof(minScore), minScore, "min_score must be between 0.3 and 0.85.");
            }

            return new Options(High: minScore, Low: 0.1f, NewTrack: Math.Min(0.95f, minScore + 0.1f));
        }

        /// <summary>
        /// F7, <c>detection.keep_weak</c>: the second tracker's, fed only the detections below the camera's threshold that the camera's own
        /// tracker (<see cref="FromMinScore"/>, unchanged) did not take. A track starts from the floor (0.1 to 0.3).
        /// </summary>
        public static Options Weak(float floor)
        {
            if (float.IsNaN(floor) || floor < 0.1f || floor > MinScoreFloor)
            {
                throw new ArgumentOutOfRangeException(nameof(floor), floor, "The weak floor must be between 0.1 and 0.3.");
            }

            return new Options(High: floor, Low: 0.1f, NewTrack: floor);
        }
    }
}
