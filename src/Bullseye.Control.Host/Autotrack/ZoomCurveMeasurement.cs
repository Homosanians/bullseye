using System.Globalization;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Onvif;

// A part of PtzService's response measurement, kept beside the rest of autotrack.
namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// The zoom curve of the response measurement: how many times narrower the camera's picture is at a few zoom levels than at its widest.
/// At each level, widest first, the camera is zoomed there (pointing where the measurement began) and given time to focus; a frame of its live picture is
/// taken (the AI host's small grey copy); it turns a small known step on pan by an absolute move; once it settled, a second frame is taken; and the shift
/// between the two is found by phase correlation (<see cref="PhaseCorrelation"/>). The pixels a unit of pan moves the picture, over the same at the widest,
/// is the narrowing at that level: exactly what autotrack's speeds at zoom and its zoom sizes need. The step at each level is sized from the curve so far so
/// that the shift is about <see cref="ZoomCurveShift"/> of the picture, and taken again once, smaller or larger, when the match was unclear or the shift tiny.
/// A level that fails is left out and said why in <see cref="PtzResponse.Missing"/>; the widest failing leaves no curve. The turn back at the end of the
/// measurement puts the pan, tilt and zoom back.
/// </summary>
public sealed partial class PtzService
{
    /// <summary>The zoom levels measured, as shares of the camera's absolute zoom range, widest first.</summary>
    private static readonly double[] ZoomCurveLevels = [0, 0.25, 0.5, 0.75, 1];

    /// <summary>The shift a step aims for, as a share of the picture's width: far inside what phase correlation finds (half the picture), several pixels of the 64-wide copy.</summary>
    private const double ZoomCurveShift = 0.2;

    /// <summary>A shift under this share of the picture (under 4 pixels of the 64-wide copy) is taken again with a larger step, for a finer reading.</summary>
    private const double ZoomCurveSmall = 0.06;

    /// <summary>An unclear match is taken again with the step this much smaller: a shift too large for the picture is the usual reason after a wrong guess.</summary>
    private const double ZoomCurveShrink = 1.0 / 3;

    /// <summary>A tiny shift is taken again with the step at most this much larger.</summary>
    private const double ZoomCurveMostGrow = 4;

    /// <summary>A read of the pan that moved under this share of the step sent is a position that does not follow the camera: the step sent is taken instead.</summary>
    private const double ZoomCurveReadFollows = 0.25;

    /// <summary>The two takes of a level (a step and the step back) must give narrowings this close, as a share of the larger: else something moved in the picture.</summary>
    private const double ZoomCurveAgree = 0.15;

    /// <summary>A level whose narrowing is above this many times the one the levels below it predict is a bad reading.</summary>
    private const double ZoomCurveMostAbove = 2.5;

    /// <summary>A level whose narrowing is below this share of the one the levels below it predict is a bad reading.</summary>
    private const double ZoomCurveMostBelow = 0.4;

    /// <summary>No optical zoom narrows the picture more than this many times: a reading above it is a bad one.</summary>
    private const double ZoomCurveCeiling = 60;

    /// <summary>The time of the overall budget kept back from the zoom curve for the turn back at the end of the measurement.</summary>
    private static readonly TimeSpan ZoomCurveTurnBackReserve = TimeSpan.FromSeconds(20);

    /// <summary>What one level came to: the zoom level read, the pixels a unit of pan moved the picture and its direction, and the smaller shift's share; or why not.</summary>
    private sealed record ZoomShot(double Level, double PixelsPerUnit, double DirectionX, double DirectionY, double Share, string? Why, bool Unclear)
    {
        public static ZoomShot Failed(string why, bool unclear = false) => new(0, 0, 0, 0, 0, why, unclear);
    }

    /// <summary>One turn of a level: the shift it made in the picture, the pan units it turned, their sign, and the frame after it; or why not.</summary>
    private sealed record ZoomTake(PictureOffset Offset, double Units, double Sign, PictureSample After, string? Why, bool Unclear)
    {
        public static ZoomTake Failed(string why, bool unclear = false) => new(default, 0, 0, null!, why, unclear);
    }

    private const string Unlined = "the picture before and after a small turn did not line up (a blank, dark or busy scene)";

    /// <summary>
    /// The zoom curve's points, widest first (an empty list where none was measured), with what was left out added to <paramref name="missing"/>. A camera with no
    /// absolute zoom has no curve and nothing is said: there is no zoom to narrow. <paramref name="until"/> is the end of the measurement's budget: the curve
    /// stops in time to leave <see cref="ZoomCurveTurnBackReserve"/> for the turn back. At the end the camera is zoomed back to where it began, so that a turn
    /// back that fails later does not leave it zoomed in.
    /// </summary>
    private async Task<IReadOnlyList<NarrowingPoint>> ZoomCurveAsync(
        string cameraId, IPtz ptz, PtzPosition start, double panShare, Dictionary<string, string> missing, DateTimeOffset until, CancellationToken token)
    {
        PtzNode node = ptz.Node;
        if (node.AbsoluteZoom is not { Width: > 0 } zoomRange)
        {
            return [];
        }

        if (!node.CanAbsolute || node.AbsolutePan is not { Width: > 0 } panRange || start.Pan is null)
        {
            missing[PtzResponseGaps.ZoomCurve] = "This camera takes no absolute pan and zoom, so how much its zoom narrows the picture was not measured. Autotrack uses a rough guess.";
            return [];
        }

        if (start.Zoom is null)
        {
            // Nothing would bring the zoom back: an absolute move without a zoom leaves it where the curve's last level put it, fully zoomed in.
            missing[PtzResponseGaps.ZoomCurve] = "How much the zoom narrows the picture was not measured: the camera does not say how far it is zoomed, so it could "
                + "not be zoomed back. Autotrack uses a rough guess.";
            return [];
        }

        if (await PictureAsync(cameraId, token).ConfigureAwait(false) is null)
        {
            missing[PtzResponseGaps.ZoomCurve] = "The camera's live picture was not available (detection is not running on it), so how much its zoom narrows the picture was not "
                + "measured. Autotrack uses a rough guess. Switch detection on for this camera and measure again.";
            return [];
        }

        TimeSpan allowed = until - ZoomCurveTurnBackReserve - time.GetUtcNow();
        if (allowed > options.ResponseZoomCurveBudget)
        {
            allowed = options.ResponseZoomCurveBudget;
        }

        if (allowed <= TimeSpan.Zero)
        {
            missing[PtzResponseGaps.ZoomCurve] = "How much the zoom narrows the picture was not measured: the measurement had no time left for it. Autotrack uses a rough guess.";
            return [];
        }

        using var limit = new CancellationTokenSource(allowed, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, limit.Token);
        var points = new List<NarrowingPoint>();
        var gaps = new List<(double Level, string Text)>();
        ZoomShot? widest = null;
        int index = 0;
        try
        {
            for (; index < ZoomCurveLevels.Length; index++)
            {
                double level = ZoomCurveLevels[index];
                double amount = ZoomCurveShift * panShare * panRange.Width / Predicted(points, level);
                ZoomShot shot = await ZoomShotAsync(cameraId, ptz, start, zoomRange, panRange, level, amount, widest, linked.Token).ConfigureAwait(false);
                if (shot.Unclear)
                {
                    shot = await ZoomShotAsync(cameraId, ptz, start, zoomRange, panRange, level, amount * ZoomCurveShrink, widest, linked.Token).ConfigureAwait(false);
                }
                else if (shot.Why is null && shot.Share < ZoomCurveSmall)
                {
                    double grow = Math.Clamp(ZoomCurveShift / Math.Max(shot.Share, 1e-6), 1, ZoomCurveMostGrow);
                    ZoomShot again = await ZoomShotAsync(cameraId, ptz, start, zoomRange, panRange, level, amount * grow, widest, linked.Token).ConfigureAwait(false);
                    shot = again.Why is null ? again : shot;
                }

                double times = widest is null ? 1 : shot.PixelsPerUnit / widest.PixelsPerUnit;
                if (shot.Why is null && times > ZoomCurveCeiling)
                {
                    shot = ZoomShot.Failed("the picture moved far more than a zoom narrows it");
                }

                if (shot.Why is { } why)
                {
                    if (widest is null)
                    {
                        missing[PtzResponseGaps.ZoomCurve] = $"How much the zoom narrows the picture was not measured: at the widest zoom {why}. Autotrack uses a rough guess.";
                        return [];
                    }

                    gaps.Add((level, $"At {Percent(level)} zoom {why}, so that level was left out."));
                    continue;
                }

                widest ??= shot;
                points.Add(new NarrowingPoint(Math.Round(shot.Level, 4), Math.Round(times, 3)));
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        {
            gaps.Add((2, index < ZoomCurveLevels.Length
                ? $"The zoom curve ran out of time at {Percent(ZoomCurveLevels[index])} zoom, so the levels from there on were left out."
                : "The zoom curve ran out of time."));
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            gaps.Add((2, $"The camera refused a move at {Percent(ZoomCurveLevels[Math.Min(index, ZoomCurveLevels.Length - 1)])} zoom, so the levels from there on were left out."));
        }

        await ZoomBackAsync(cameraId, ptz, start, token).ConfigureAwait(false);

        IReadOnlyList<NarrowingPoint> kept = Fitting(points, gaps);
        string said = string.Join(" ", gaps.OrderBy(gap => gap.Level).Select(gap => gap.Text));
        if (NarrowingCurve.Of(kept) is null)
        {
            missing[PtzResponseGaps.ZoomCurve] = gaps.Count > 0
                ? "How much the zoom narrows the picture was not measured. " + said + " Autotrack uses a rough guess."
                : "How much the zoom narrows the picture was not measured. Autotrack uses a rough guess.";
            return [];
        }

        if (gaps.Count > 0)
        {
            missing[PtzResponseGaps.ZoomCurve] = said;
        }

        return kept;
    }

    /// <summary>
    /// The levels measured that fit together: those a monotone curve keeps (<see cref="NarrowingCurve.Of"/>: a reading far above the levels after it, as a
    /// passing car makes, is left out, never smoothed), then, from the third on, only those within <see cref="ZoomCurveMostBelow"/> to
    /// <see cref="ZoomCurveMostAbove"/> of what the two kept below them predict. The check comes after the curve's own, so that one bad level does not throw out
    /// the good ones above it. What is left out is added to <paramref name="gaps"/>.
    /// </summary>
    private static List<NarrowingPoint> Fitting(List<NarrowingPoint> points, List<(double Level, string Text)> gaps)
    {
        IReadOnlyList<NarrowingPoint> monotone = NarrowingCurve.Of(points)?.Points ?? [];
        var kept = new List<NarrowingPoint>();
        foreach (NarrowingPoint point in points)
        {
            bool fits = monotone.Contains(point);
            if (fits && kept.Count >= 2)
            {
                double predicted = Predicted(kept, point.Level);
                fits = point.Times <= predicted * ZoomCurveMostAbove && point.Times >= predicted * ZoomCurveMostBelow;
            }

            if (fits)
            {
                kept.Add(point);
            }
            else
            {
                gaps.Add((point.Level, $"At {Percent(point.Level)} zoom the narrowing measured did not fit the other levels (something may have moved in the picture), so that level was left out."));
            }
        }

        return kept;
    }

    /// <summary>The camera zoomed back to where the measurement began, pointing there, and settled; a failure is logged and left to the turn back.</summary>
    private async Task ZoomBackAsync(string cameraId, IPtz ptz, PtzPosition start, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await CallAsync(cameraId, PtzOperation.Move, call => ptz.AbsoluteMoveAsync(new PtzPosition(start.Pan, start.Tilt, start.Zoom), call), token).ConfigureAwait(false);
            await SettleAsync(cameraId, ptz, token, new PtzPoint(start.Pan, start.Tilt, start.Zoom)).ConfigureAwait(false);
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            ControlLog.PtzResponseProblem(_logger, cameraId, "the zoom was not put back after the zoom curve: " + failure.Type);
        }
    }

    /// <summary>
    /// The narrowing expected at <paramref name="level"/> from the points so far, to size its step: none yet is the widest (1); the widest only is the guess; two
    /// or more, the line through the last two, never below the last.
    /// </summary>
    private static double Predicted(List<NarrowingPoint> points, double level)
    {
        if (points.Count == 0)
        {
            return 1;
        }

        if (points.Count == 1)
        {
            return Math.Max(1, NarrowingCurve.Guess.At(level));
        }

        NarrowingPoint last = points[^1];
        NarrowingPoint before = points[^2];
        double slope = last.Level > before.Level ? (last.Times - before.Times) / (last.Level - before.Level) : 0;
        return Math.Max(last.Times, last.Times + (slope * (level - last.Level)));
    }

    /// <summary>
    /// One level, taken twice: zoomed there pointing where the measurement began, a frame, a turn of <paramref name="amount"/> on pan toward the side with room
    /// and a frame once it settled, then the turn back and a frame again. Each turn's shift over the pan it turned is a reading; the two must agree within
    /// <see cref="ZoomCurveAgree"/>, or something moved in the picture. <paramref name="widest"/> is the widest level's: a shift the other way from it is a match
    /// gone wrong (a shift past half the picture reads as one the other way), so it is unclear, as is a turn back that does not go back.
    /// </summary>
    private async Task<ZoomShot> ZoomShotAsync(
        string cameraId, IPtz ptz, PtzPosition start, PtzRange zoomRange, PtzRange panRange, double level, double amount, ZoomShot? widest, CancellationToken token)
    {
        double zoom = zoomRange.Min + (level * zoomRange.Width);
        await CallAsync(cameraId, PtzOperation.Move, call => ptz.AbsoluteMoveAsync(new PtzPosition(start.Pan, start.Tilt, zoom), call), token).ConfigureAwait(false);
        PtzStatus? there = await SettleAsync(cameraId, ptz, token, new PtzPoint(start.Pan, start.Tilt, zoom)).ConfigureAwait(false);
        if (there?.Position is not { Pan: { } from } at)
        {
            return ZoomShot.Failed("the camera's position could not be read");
        }

        double read = at.Zoom is { } reported ? Math.Clamp((reported - zoomRange.Min) / zoomRange.Width, 0, 1) : level;
        await options.Pause(options.ResponseFocusWait, token).ConfigureAwait(false);
        PictureSample? before = await FreshPictureAsync(cameraId, null, token).ConfigureAwait(false);
        if (before is null)
        {
            return ZoomShot.Failed("no new frame of the live picture came");
        }

        double target = panRange.Clamp(TowardLow(from, panRange) ? from - amount : from + amount);
        ZoomTake outward = await TakeAsync(cameraId, ptz, panRange, before, from, target, at.Tilt, token).ConfigureAwait(false);
        if (outward.Why is { } outWhy)
        {
            return ZoomShot.Failed(outWhy, outward.Unclear);
        }

        ZoomTake back = await TakeAsync(cameraId, ptz, panRange, outward.After, target, from, at.Tilt, token).ConfigureAwait(false);
        if (back.Why is { } backWhy)
        {
            return ZoomShot.Failed(backWhy, back.Unclear);
        }

        // The picture's direction for a unit of pan toward the high end of the range: the same at every zoom, and the same for the turn and the turn back.
        (double outX, double outY) = (outward.Sign * outward.Offset.X / outward.Offset.Length, outward.Sign * outward.Offset.Y / outward.Offset.Length);
        (double backX, double backY) = (back.Sign * back.Offset.X / back.Offset.Length, back.Sign * back.Offset.Y / back.Offset.Length);
        if ((outX * backX) + (outY * backY) <= 0 || (widest is not null && ((outX * widest.DirectionX) + (outY * widest.DirectionY)) <= 0))
        {
            return ZoomShot.Failed(Unlined, unclear: true);
        }

        double first = outward.Offset.Length / outward.Units;
        double second = back.Offset.Length / back.Units;
        if (Math.Abs(first - second) > ZoomCurveAgree * Math.Max(first, second))
        {
            return ZoomShot.Failed("two small turns did not agree on how far the picture moved (something moved in it)");
        }

        return new ZoomShot(read, (first + second) / 2, outX, outY, Math.Min(outward.Offset.Length, back.Offset.Length) / before.Width, null, false);
    }

    /// <summary>One turn on pan from <paramref name="from"/> to <paramref name="target"/>, settled, and the shift it made since <paramref name="before"/>.</summary>
    private async Task<ZoomTake> TakeAsync(
        string cameraId, IPtz ptz, PtzRange panRange, PictureSample before, double from, double target, double? tilt, CancellationToken token)
    {
        double sent = target - from;
        await CallAsync(cameraId, PtzOperation.Move, call => ptz.AbsoluteMoveAsync(new PtzPosition(target, tilt, null), call), token).ConfigureAwait(false);

        // Settled at the target within a tenth of the step: the usual tolerance (a fiftieth of the range) is wider than a step zoomed in, and would take the
        // camera as there before it set off.
        PtzStatus? turned = await SettleAsync(cameraId, ptz, token, new PtzPoint(target, tilt, null), (Math.Max(Math.Abs(sent) * 0.1, 1e-6), double.MaxValue)).ConfigureAwait(false);
        double moved = turned?.Position?.Pan is { } to ? Unwrapped(to - from, panRange.Width) : 0;
        await options.Pause(options.ResponsePictureLag, token).ConfigureAwait(false);
        PictureSample? after = await FreshPictureAsync(cameraId, before, token).ConfigureAwait(false);
        if (after is null)
        {
            return ZoomTake.Failed("no new frame of the live picture came");
        }

        if (PhaseCorrelation.Shift(before, after) is not { Sure: true } offset)
        {
            return ZoomTake.Failed(Unlined, unclear: true);
        }

        bool follows = sent != 0 && Math.Abs(moved) >= ZoomCurveReadFollows * Math.Abs(sent);
        double units = follows ? Math.Abs(moved) : Math.Abs(sent);
        if ((offset.Length < PictureShift.LeastPixels && !follows) || units <= 0 || offset.Length <= 0)
        {
            return ZoomTake.Failed("the camera did not turn");
        }

        return new ZoomTake(offset, units, Math.Sign(follows ? moved : sent), after, null, false);
    }

    /// <summary>
    /// A frame of the camera's live picture newer than the one there when this is called and than <paramref name="earlier"/>, within
    /// <see cref="PtzOptions.PictureLimit"/>; null when none came. Newer by the frames' own order, never against this host's clock (2026-11-16): a frame's time
    /// is the camera's clock corrected by its offset (the AI host sends the frame's own time, not when it decoded it), and a camera whose clock drifts seconds
    /// from the box's never looked fresh behind, or passed an old frame as fresh ahead.
    /// </summary>
    private async Task<PictureSample?> FreshPictureAsync(string cameraId, PictureSample? earlier, CancellationToken token)
    {
        long begun = System.Diagnostics.Stopwatch.GetTimestamp();
        PictureSample? mark = await PictureAsync(cameraId, token).ConfigureAwait(false);
        while (System.Diagnostics.Stopwatch.GetElapsedTime(begun) < options.PictureLimit)
        {
            await options.Pause(options.VerifyPoll, token).ConfigureAwait(false);
            if (await PictureAsync(cameraId, token).ConfigureAwait(false) is not { } picture)
            {
                continue;
            }

            if (mark is null || (earlier is not null && picture.At <= earlier.At))
            {
                mark ??= picture;
                continue;
            }

            if (picture.At > mark.At)
            {
                return picture;
            }
        }

        return null;
    }

    /// <summary>A move on an axis that may turn all the way round, the short way: past half the range is the seam crossed.</summary>
    private static double Unwrapped(double move, double width) =>
        move > width / 2 ? move - width : move < -width / 2 ? move + width : move;

    private static string Percent(double level) => (level * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}
