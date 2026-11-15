using System.Globalization;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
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

    /// <summary>What one step at one zoom level came to: the zoom level read, the pixels a unit of pan moved the picture and its direction, and the shift's share; or why not.</summary>
    private sealed record ZoomShot(double Level, double PixelsPerUnit, double DirectionX, double DirectionY, double Share, string? Why, bool Unclear)
    {
        public static ZoomShot Failed(string why, bool unclear = false) => new(0, 0, 0, 0, 0, why, unclear);
    }

    /// <summary>
    /// The zoom curve's points, widest first (an empty list where none was measured), with what was left out added to <paramref name="missing"/>. A camera with no
    /// absolute zoom has no curve and nothing is said: there is no zoom to narrow.
    /// </summary>
    private async Task<IReadOnlyList<NarrowingPoint>> ZoomCurveAsync(string cameraId, IPtz ptz, PtzPosition start, double panShare, Dictionary<string, string> missing, CancellationToken token)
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

        if (await PictureAsync(cameraId, token).ConfigureAwait(false) is null)
        {
            missing[PtzResponseGaps.ZoomCurve] = "The camera's live picture was not available (detection is not running on it), so how much its zoom narrows the picture was not "
                + "measured. Autotrack uses a rough guess. Switch detection on for this camera and measure again.";
            return [];
        }

        using var limit = new CancellationTokenSource(options.ResponseZoomCurveBudget, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, limit.Token);
        var points = new List<NarrowingPoint>();
        var gaps = new List<string>();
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

                if (shot.Why is { } why)
                {
                    if (widest is null)
                    {
                        missing[PtzResponseGaps.ZoomCurve] = $"How much the zoom narrows the picture was not measured: at the widest zoom {why}. Autotrack uses a rough guess.";
                        return [];
                    }

                    gaps.Add($"At {Percent(level)} zoom {why}, so that level was left out.");
                    continue;
                }

                widest ??= shot;
                points.Add(new NarrowingPoint(Math.Round(shot.Level, 4), Math.Round(shot.PixelsPerUnit / widest.PixelsPerUnit, 3)));
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        {
            gaps.Add(index < ZoomCurveLevels.Length
                ? $"The zoom curve ran out of time at {Percent(ZoomCurveLevels[index])} zoom, so the levels from there on were left out."
                : "The zoom curve ran out of time.");
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            gaps.Add($"The camera refused a move at {Percent(ZoomCurveLevels[Math.Min(index, ZoomCurveLevels.Length - 1)])} zoom, so the levels from there on were left out.");
        }

        if (NarrowingCurve.Of(points) is null)
        {
            missing[PtzResponseGaps.ZoomCurve] = gaps.Count > 0
                ? "How much the zoom narrows the picture was not measured. " + string.Join(" ", gaps) + " Autotrack uses a rough guess."
                : "How much the zoom narrows the picture was not measured. Autotrack uses a rough guess.";
            return [];
        }

        if (gaps.Count > 0)
        {
            missing[PtzResponseGaps.ZoomCurve] = string.Join(" ", gaps);
        }

        return points;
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
    /// One step at one zoom level: zoomed there pointing where the measurement began, a frame, a turn of <paramref name="amount"/> on pan toward the side with
    /// room, a frame once it settled, and the shift between them. <paramref name="widest"/> is the widest level's shot: a shift the other way from it is a match
    /// gone wrong (a shift past half the picture reads as one the other way), so it is unclear.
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
        PictureSample? before = await FreshPictureAsync(cameraId, null, DateTimeOffset.UtcNow, token).ConfigureAwait(false);
        if (before is null)
        {
            return ZoomShot.Failed("no new frame of the live picture came");
        }

        double target = panRange.Clamp(TowardLow(from, panRange) ? from - amount : from + amount);
        double sent = target - from;
        await CallAsync(cameraId, PtzOperation.Move, call => ptz.AbsoluteMoveAsync(new PtzPosition(target, at.Tilt, null), call), token).ConfigureAwait(false);
        // Settled at the target within a tenth of the step: the usual tolerance (a fiftieth of the range) is wider than a step zoomed in, and would take the
        // camera as there before it set off.
        PtzStatus? turned = await SettleAsync(cameraId, ptz, token, new PtzPoint(target, at.Tilt, null), (Math.Max(Math.Abs(sent) * 0.1, 1e-6), zoomRange.Width)).ConfigureAwait(false);
        double moved = turned?.Position?.Pan is { } to ? Unwrapped(to - from, panRange.Width) : 0;
        await options.Pause(options.ResponsePictureLag, token).ConfigureAwait(false);
        PictureSample? after = await FreshPictureAsync(cameraId, before, DateTimeOffset.UtcNow, token).ConfigureAwait(false);
        if (after is null)
        {
            return ZoomShot.Failed("no new frame of the live picture came");
        }

        if (PhaseCorrelation.Shift(before, after) is not { Sure: true } offset)
        {
            return ZoomShot.Failed("the picture before and after a small turn did not line up (a blank, dark or busy scene)", unclear: true);
        }

        bool follows = sent != 0 && Math.Abs(moved) >= ZoomCurveReadFollows * Math.Abs(sent);
        if (offset.Length < PictureShift.LeastPixels && !follows)
        {
            return ZoomShot.Failed("the camera did not turn");
        }

        double units = follows ? Math.Abs(moved) : Math.Abs(sent);
        if (units <= 0 || offset.Length <= 0)
        {
            return ZoomShot.Failed("the camera did not turn");
        }

        // The picture's direction for a unit of pan toward the high end of the range: the same at every zoom.
        double sign = Math.Sign(follows ? moved : sent);
        double dirX = sign * offset.X / offset.Length;
        double dirY = sign * offset.Y / offset.Length;
        if (widest is not null && ((dirX * widest.DirectionX) + (dirY * widest.DirectionY)) <= 0)
        {
            return ZoomShot.Failed("the picture before and after a small turn did not line up (a blank, dark or busy scene)", unclear: true);
        }

        return new ZoomShot(read, offset.Length / units, dirX, dirY, offset.Length / before.Width, null, false);
    }

    /// <summary>
    /// A frame of the camera's live picture taken at or after <paramref name="notBefore"/> and newer than <paramref name="earlier"/>: a few tries, a poll
    /// apart; null when none came.
    /// </summary>
    private async Task<PictureSample?> FreshPictureAsync(string cameraId, PictureSample? earlier, DateTimeOffset notBefore, CancellationToken token)
    {
        for (int attempt = 0; attempt < PictureTries; attempt++)
        {
            if (await PictureAsync(cameraId, token).ConfigureAwait(false) is { } picture && picture.At >= notBefore && (earlier is null || picture.At > earlier.At))
            {
                return picture;
            }

            await options.Pause(options.VerifyPoll, token).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>A move on an axis that may turn all the way round, the short way: past half the range is the seam crossed.</summary>
    private static double Unwrapped(double move, double width) =>
        move > width / 2 ? move - width : move < -width / 2 ? move + width : move;

    private static string Percent(double level) => (level * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}
