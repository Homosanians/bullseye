import type { TFunction } from 'i18next';
import type { ChartTooltipRow } from '../../components/ChartTooltip';
import { kindLabel } from '../../events/eventWords';
import type { ZoneClock } from '../zoneClock';
import type { ReplayZone } from './ReplayOverlay';
import type { StripSeries, StripTrack } from './replayTrace';
import { noFootageAt, wokenAt } from './stripLayout';

/*
 * The words of the replay strip's tooltips (ChartTooltip): what a lane shows at a moment, and a
 * track's whole life. Only what the trace holds; never a code.
 */

/** What a tooltip shows: its muted first line and its rows. */
export interface StripTip {
  heading: string;
  rows: ChartTooltipRow[];
}

/** The lanes that have a tooltip of a moment. */
export type MomentLane = 'motion' | 'gate' | 'detector' | 'score';

/** What the tooltip words need besides the series. */
export interface TipContext {
  t: TFunction;
  clock: ZoneClock;
  zones: readonly ReplayZone[];
}

const score = (value: number) => value.toFixed(2);

/** The last item at or before `atMs` (by its `atMs`), else the first after it; null when there are none. */
function lastAtOrBefore<T extends { atMs: number }>(items: readonly T[], atMs: number): T | null {
  let found: T | null = null;
  for (const item of items) {
    if (item.atMs > atMs) return found ?? item;
    found = item;
  }
  return found;
}

/** A length in words: "6.4 s" under a minute, "2 min 5 s" past it. */
export function lengthWords(t: TFunction, ms: number): string {
  const seconds = Math.max(0, ms) / 1000;
  if (seconds < 60) return t('analysisReplay.strip.tip.seconds', { value: seconds.toFixed(1) });
  const whole = Math.round(seconds);
  return t('analysisReplay.strip.tip.minutes', {
    minutes: Math.floor(whole / 60),
    seconds: whole % 60,
  });
}

function motionStateWords(t: TFunction, state: string): string {
  if (state === 'active') return t('analysisReplay.strip.tip.motionState.active');
  if (state === 'settling') return t('analysisReplay.strip.tip.motionState.settling');
  if (state === 'quiet') return t('analysisReplay.strip.tip.motionState.quiet');
  return t('analysisReplay.other');
}

/** A woken run's cause in short words, for its band and the tooltips. */
export function causeWords(t: TFunction, cause: string): string {
  switch (cause) {
    case 'always':
      return t('analysisReplay.strip.cause.always');
    case 'motion':
      return t('analysisReplay.strip.cause.motion');
    case 'trigger':
      return t('analysisReplay.strip.cause.trigger');
    case 'ptz':
      return t('analysisReplay.strip.cause.ptz');
    case 'floor':
      return t('analysisReplay.strip.cause.floor');
    case 'motion_lookback':
      return t('analysisReplay.strip.cause.motionLookback');
    default:
      return t('analysisReplay.other');
  }
}

/** The motion lane's row at `atMs`: its state against the wake line. */
function motionRows(series: StripSeries, atMs: number, { t }: TipContext): ChartTooltipRow[] {
  const name = t('analysisReplay.strip.lane.motion');
  const sample = noFootageAt(series, atMs) ? null : lastAtOrBefore(series.motion, atMs);
  const value = noFootageAt(series, atMs)
    ? t('analysisReplay.gap.noFootage')
    : sample === null
      ? t('analysisReplay.strip.tip.notSampled')
      : motionStateWords(t, sample.state);
  return [{ key: 'motion', name, value }];
}

/** The detector's rows at `atMs`: awake or asleep, and what woke it. */
function detectorRows(series: StripSeries, atMs: number, { t }: TipContext): ChartTooltipRow[] {
  const name = t('analysisReplay.strip.lane.detector');
  if (noFootageAt(series, atMs))
    return [{ key: 'detector', name, value: t('analysisReplay.gap.noFootage') }];
  const run = wokenAt(series, atMs);
  if (run === null) return [{ key: 'detector', name, value: t('analysisReplay.strip.tip.asleep') }];
  return [
    { key: 'detector', name, value: t('analysisReplay.strip.tip.awake') },
    { key: 'cause', name: t('analysisReplay.strip.tip.wokenBy'), value: causeWords(t, run.cause) },
  ];
}

/** The best score's rows at `atMs`: the score of the frame the detector last looked at, and its label. */
function scoreRows(series: StripSeries, atMs: number, { t }: TipContext): ChartTooltipRow[] {
  const name = t('analysisReplay.strip.lane.score');
  if (noFootageAt(series, atMs))
    return [{ key: 'score', name, value: t('analysisReplay.gap.noFootage') }];
  const run = wokenAt(series, atMs);
  const frame =
    run === null
      ? null
      : lastAtOrBefore(
          series.detector.filter((one) => one.atMs >= run.from && one.atMs < run.to),
          atMs,
        );
  if (frame === null) return [{ key: 'score', name, value: t('analysisReplay.strip.tip.asleep') }];
  if (frame.best === null)
    return [{ key: 'score', name, value: t('analysisReplay.strip.tip.nothingFound') }];
  return [
    { key: 'score', name, value: score(frame.best) },
    ...(frame.label === null
      ? []
      : [
          {
            key: 'label',
            name: t('analysisReplay.strip.tip.label'),
            value: kindLabel(frame.label),
          },
        ]),
  ];
}

/** A lane's tooltip at `atMs`: the moment, then the lane's state. */
export function momentTip(
  lane: MomentLane,
  series: StripSeries,
  atMs: number,
  context: TipContext,
): StripTip {
  const rows =
    lane === 'motion'
      ? motionRows(series, atMs, context)
      : lane === 'score'
        ? scoreRows(series, atMs, context)
        : detectorRows(series, atMs, context);
  return { heading: context.clock.clock(atMs), rows };
}

/** The slider's tooltip, while it has the keyboard: every lane's state at the playhead. */
export function playheadTip(series: StripSeries, atMs: number, context: TipContext): StripTip {
  return {
    heading: context.clock.clock(atMs),
    rows: [
      ...motionRows(series, atMs, context),
      ...detectorRows(series, atMs, context),
      ...scoreRows(series, atMs, context),
    ],
  };
}

/**
 * A track bar's tooltip: its label and number, its best score and its score at `atMs`, its start,
 * end and length, confirmed or weak, reported or not, and each zone it entered and when.
 */
export function trackTip(
  track: StripTrack,
  atMs: number,
  { t, clock, zones }: TipContext,
): StripTip {
  const number = track.weak
    ? t('analysisReplay.overlay.weakTrackNumber', { number: track.track })
    : t('analysisReplay.overlay.trackNumber', { number: track.track });
  const heading =
    track.label === null
      ? number
      : t('analysisReplay.strip.tip.trackTitle', { label: kindLabel(track.label), number });
  const best = track.scores.reduce<number | null>(
    (most, one) => (most === null || one.score > most ? one.score : most),
    null,
  );
  const now = lastAtOrBefore(track.scores, atMs);
  const notSeen = t('analysisReplay.strip.tip.notSeen');
  // Zones by name; those since deleted once, at the first entry into one of them.
  const entered: { key: string; zone: string; atMs: number }[] = [];
  for (const one of track.zones) {
    const name = zones.find((zone) => zone.id === one.zoneId)?.name;
    if (name !== undefined) entered.push({ key: one.zoneId, zone: name, atMs: one.atMs });
    else if (!entered.some((row) => row.key === '')) {
      entered.push({ key: '', zone: t('analysisReplay.strip.tip.deletedZone'), atMs: one.atMs });
    }
  }
  return {
    heading,
    rows: [
      {
        key: 'best',
        name: t('analysisReplay.strip.lane.score'),
        value: best === null ? notSeen : score(best),
      },
      {
        key: 'now',
        name: t('analysisReplay.strip.tip.atMoment', { time: clock.clock(atMs) }),
        value: now === null ? notSeen : score(now.score),
      },
      { key: 'start', name: t('analysisReplay.strip.tip.start'), value: clock.clock(track.fromMs) },
      { key: 'end', name: t('analysisReplay.strip.tip.end'), value: clock.clock(track.toMs) },
      {
        key: 'length',
        name: t('analysisReplay.strip.tip.length'),
        value: lengthWords(t, track.toMs - track.fromMs),
      },
      {
        key: 'state',
        name: t('analysisReplay.strip.tip.state'),
        value: track.weak
          ? t('analysisReplay.strip.tip.weak')
          : track.confirmedMs !== null
            ? t('analysisReplay.track.confirmed')
            : t('analysisReplay.strip.tip.notConfirmed'),
      },
      {
        key: 'event',
        name: t('analysisReplay.strip.tip.event'),
        value:
          track.reportedMs !== null
            ? t('analysisReplay.track.reported')
            : t('analysisReplay.strip.tip.notReported'),
      },
      ...(track.zones.length === 0
        ? [
            {
              key: 'zones',
              name: t('analysisReplay.strip.tip.zones'),
              value: t('analysisReplay.strip.tip.noZones'),
            },
          ]
        : entered.map((row) => ({
            key: `zone-${row.key}`,
            name: t('analysisReplay.strip.tip.entered', { zone: row.zone }),
            value: clock.clock(row.atMs),
          }))),
    ],
  };
}
