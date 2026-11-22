import {
  memo,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type KeyboardEvent,
  type MouseEvent,
  type PointerEvent,
} from 'react';
import { useTranslation } from 'react-i18next';
import { ChartTooltip } from '../../components/ChartTooltip';
import { tooltipLeft } from '../../components/chartScale';
import { InfoTip } from '../../components/InfoTip';
import { ZoneClock } from '../zoneClock';
import type { ReplayZone } from './ReplayOverlay';
import type { StripSeries } from './replayTrace';
import {
  layoutStrip,
  timeAlong,
  trackKey,
  type StripLayout,
  type StripPoint,
  type StripSpan,
} from './stripLayout';
import {
  causeWords,
  momentTip,
  playheadTip,
  trackTip,
  type MomentLane,
  type StripTip,
} from './stripTips';
import styles from './replayStrip.module.css';

export interface ReplayStripProps {
  /** The trace's strip series in the player's time (`trace.series(playerStream)`). */
  series: StripSeries;
  /** The span the replay was asked for, in the player's time; the pre-roll before it is never drawn. */
  span: StripSpan;
  /** The player's moment, drawn as a line. */
  playheadMs: number;
  /** A tap or a key on the strip: the player goes to this moment. */
  onSeek: (ms: number) => void;
  /** The weak tracks' bars too (the overlay's weak layer). */
  weak?: boolean;
  /** The clock the tooltips' times are told on. */
  clock?: ZoneClock;
  /** The camera's zones, for the names of the zones a track entered. */
  zones?: readonly ReplayZone[];
}

/** The browser's clock, for a strip given none. */
const BROWSER_CLOCK = new ZoneClock();
const NO_ZONES: readonly ReplayZone[] = [];

/** What the pointer is over: a lane at a fraction along the span, and on the tracks lane, a bar. */
interface Hover {
  lane: MomentLane | 'tracks';
  at: number;
  track: string | null;
}

const HOVER_LANES: readonly string[] = ['motion', 'gate', 'detector', 'score', 'tracks'];

/** Half the "No footage" pill's width at most, so its middle is kept this far inside the strip. */
const GAP_WORDS_HALF = 'calc(var(--size-replay-gap-words) / 2)';
/** A key's step along the strip. */
const KEY_STEP_MS = 1_000;

const percent = (fraction: number) => `${String(Math.round(fraction * 10_000) / 100)}%`;
const stretch = (from: number, to: number): CSSProperties => ({
  left: percent(from),
  width: percent(Math.max(0, to - from)),
});

/** A line on a plot lane (its box 1000 wide and 100 high, 0 at the foot). */
const pointsOf = (points: readonly StripPoint[]) =>
  points
    .map(
      (point) =>
        `${String(Math.round(point.x * 1000))},${String(Math.round(100 - Math.min(1, point.y) * 100))}`,
    )
    .join(' ');

/** The motion line closed down to the foot: the area under it. */
const areaOf = (points: readonly StripPoint[]) => {
  const first = points[0];
  const last = points.at(-1);
  if (first === undefined || last === undefined) return '';
  return `${String(Math.round(first.x * 1000))},100 ${pointsOf(points)} ${String(Math.round(last.x * 1000))},100`;
};

/**
 * A woken run: its band, and its cause in words only where they fit whole (README rule 18). The
 * words are measured as drawn; a band too narrow for them shows its colour alone. Each change of
 * its size measures again.
 */
function GateBand({
  from,
  to,
  cause,
  words,
}: {
  from: number;
  to: number;
  cause: string;
  words: string;
}) {
  const band = useRef<HTMLSpanElement>(null);
  const [shown, setShown] = useState(true);
  // A new size: try the words again.
  const size = `${String(from)}:${String(to)}`;
  const [measured, setMeasured] = useState(size);
  if (measured !== size) {
    setMeasured(size);
    setShown(true);
  }
  // Drawn and cut short: drop them, before the browser paints.
  useLayoutEffect(() => {
    const element = band.current;
    if (shown && element && element.scrollWidth > element.clientWidth) setShown(false);
  }, [shown, size, words]);
  // The strip resized: try the words again.
  useLayoutEffect(() => {
    const element = band.current;
    if (!element || typeof ResizeObserver === 'undefined') return undefined;
    const observer = new ResizeObserver(() => {
      setShown(true);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, []);
  return (
    <span ref={band} data-gate={cause} className={styles.gate} style={stretch(from, to)}>
      {shown ? words : null}
    </span>
  );
}

/** The lanes, drawn again only when the layout changes (a batch, the span, the weak layer), never as the playhead moves. */
const StripLanes = memo(function StripLanes({
  layout,
  described,
  onBarFocus,
}: {
  layout: StripLayout;
  /** The focused bar's key and the id of its tooltip's words. */
  described: { key: string; id: string } | null;
  onBarFocus: (key: string | null) => void;
}) {
  const { t } = useTranslation('core');
  const lane = (row: number, name: string, about: string) => (
    <span className={styles.name} style={{ gridRow: row }}>
      <span className={styles.nameWords}>{name}</span>
      <InfoTip about={name}>{about}</InfoTip>
    </span>
  );
  return (
    <>
      {lane(1, t('analysisReplay.strip.lane.motion'), t('analysisReplay.strip.about.motion'))}
      <div className={styles.plot} data-lane="motion" style={{ gridRow: 1 }}>
        <svg
          className={styles.lines}
          viewBox="0 0 1000 100"
          preserveAspectRatio="none"
          aria-hidden="true"
        >
          {layout.motion.map((piece) => (
            <polygon
              key={piece[0]?.x}
              className={styles.motionArea}
              data-line="motion"
              points={areaOf(piece)}
            />
          ))}
          {layout.wake.map((piece) => (
            <polyline
              key={piece[0]?.x}
              className={styles.dashed}
              data-line="wake"
              points={pointsOf(piece)}
              vectorEffect="non-scaling-stroke"
            />
          ))}
        </svg>
      </div>

      {lane(2, t('analysisReplay.strip.lane.gate'), t('analysisReplay.strip.about.gate'))}
      <div className={styles.lane} data-lane="gate" style={{ gridRow: 2 }}>
        {layout.gate.map((band) => (
          <GateBand
            key={`${String(band.from)}-${band.cause}`}
            from={band.from}
            to={band.to}
            cause={band.cause}
            words={causeWords(t, band.cause)}
          />
        ))}
      </div>

      {lane(3, t('analysisReplay.strip.lane.detector'), t('analysisReplay.strip.about.detector'))}
      <div className={styles.lane} data-lane="detector" style={{ gridRow: 3 }}>
        {layout.ticks.map((x) => (
          <span key={x} data-tick="" className={styles.tick} style={{ left: percent(x) }} />
        ))}
      </div>

      {lane(4, t('analysisReplay.strip.lane.score'), t('analysisReplay.strip.about.score'))}
      <div className={styles.plot} data-lane="score" style={{ gridRow: 4 }}>
        <svg
          className={styles.lines}
          viewBox="0 0 1000 100"
          preserveAspectRatio="none"
          aria-hidden="true"
        >
          {layout.least.map((piece) => (
            <polyline
              key={piece[0]?.x}
              className={styles.dashed}
              data-line="least"
              points={pointsOf(piece)}
              vectorEffect="non-scaling-stroke"
            />
          ))}
          {layout.score.map((piece) => (
            <polyline
              key={piece[0]?.x}
              className={styles.scoreLine}
              data-line="score"
              points={pointsOf(piece)}
              vectorEffect="non-scaling-stroke"
            />
          ))}
        </svg>
      </div>

      {lane(5, t('analysisReplay.strip.lane.tracks'), t('analysisReplay.strip.about.tracks'))}
      <div className={styles.tracks} data-lane="tracks" style={{ gridRow: 5 }}>
        {layout.tracks.map((bar) => {
          const name = bar.weak
            ? t('analysisReplay.overlay.weakTrackNumber', { number: bar.track })
            : t('analysisReplay.overlay.trackNumber', { number: bar.track });
          const words = [
            name,
            ...(bar.confirmed === null ? [] : [t('analysisReplay.track.confirmed')]),
            ...(bar.reported === null ? [] : [t('analysisReplay.track.reported')]),
          ].join(', ');
          const inBar = (at: number) =>
            percent((at - bar.from) / Math.max(1e-6, bar.to - bar.from));
          return (
            <button
              key={bar.key}
              type="button"
              aria-label={words}
              aria-describedby={described?.key === bar.key ? described.id : undefined}
              data-track={bar.track}
              data-track-key={bar.key}
              data-weak={bar.weak ? '' : undefined}
              className={styles.bar}
              style={{ ...stretch(bar.from, bar.to), '--replay-row': bar.row } as CSSProperties}
              onFocus={() => {
                onBarFocus(bar.key);
              }}
              onBlur={() => {
                onBarFocus(null);
              }}
            >
              {bar.confirmed !== null && (
                <span
                  data-mark="confirmed"
                  className={styles.confirmed}
                  style={{ left: inBar(bar.confirmed) }}
                />
              )}
              {bar.reported !== null && (
                <span
                  data-mark="reported"
                  className={styles.reported}
                  style={{ left: inBar(bar.reported) }}
                />
              )}
            </button>
          );
        })}
      </div>
    </>
  );
});

/** The stretches with no footage, across every lane, with their words. */
const StripGaps = memo(function StripGaps({ gaps }: { gaps: StripLayout['gaps'] }) {
  const { t } = useTranslation('core');
  return (
    <>
      {gaps.map((gap) => (
        <span key={gap.from} data-gap="" className={styles.gap} style={stretch(gap.from, gap.to)} />
      ))}
      {/* Its words whole, on their own pill centred on the gap, wider than it if need be, kept inside the strip. */}
      {gaps.map((gap) => (
        <span
          key={gap.from}
          data-gap-words=""
          className={styles.gapWords}
          style={{
            left: `clamp(${GAP_WORDS_HALF}, ${percent((gap.from + gap.to) / 2)}, calc(100% - ${GAP_WORDS_HALF}))`,
          }}
        >
          {t('analysisReplay.gap.noFootage')}
        </span>
      ))}
    </>
  );
});

/** The player's moment: the one part that moves as the picture plays. */
function Playhead({ at }: { at: number }) {
  return <span className={styles.playhead} style={{ left: percent(at) }} />;
}

/**
 * An analysis replay along its span, under the timeline (Analysis replay, 9a): motion against the
 * wake line, when the detector was woken and by what, a tick for each frame it looked at, the best
 * score against Least score, each track's bar with its confirmed and reported marks, and the
 * stretches with no footage. Only the span asked for is drawn, never the pre-roll. It fills in as
 * the replay's batches arrive: that is its progress, with no words about it. A tap, or the keys,
 * move the player.
 */
export function ReplayStrip({
  series,
  span,
  playheadMs,
  onSeek,
  weak = false,
  clock = BROWSER_CLOCK,
  zones = NO_ZONES,
}: ReplayStripProps) {
  const { t } = useTranslation('core');
  const tipId = useId();
  const acrossRef = useRef<HTMLDivElement>(null);
  const tipRef = useRef<HTMLDivElement>(null);
  const [hover, setHover] = useState<Hover | null>(null);
  const [focusedBar, setFocusedBar] = useState<string | null>(null);
  const [sliderFocused, setSliderFocused] = useState(false);
  const layout = useMemo(
    () => layoutStrip(series, { fromMs: span.fromMs, toMs: span.toMs }, { weak }),
    [series, span.fromMs, span.toMs, weak],
  );
  const length = Math.max(1, span.toMs - span.fromMs);
  const playhead = Math.min(1, Math.max(0, (playheadMs - span.fromMs) / length));
  const seconds = Math.round(
    (Math.min(Math.max(playheadMs, span.fromMs), span.toMs) - span.fromMs) / 1000,
  );

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const at = Math.min(Math.max(playheadMs, span.fromMs), span.toMs);
    const to =
      event.key === 'ArrowRight' || event.key === 'ArrowUp'
        ? at + KEY_STEP_MS
        : event.key === 'ArrowLeft' || event.key === 'ArrowDown'
          ? at - KEY_STEP_MS
          : event.key === 'Home'
            ? span.fromMs
            : event.key === 'End'
              ? span.toMs
              : null;
    if (to === null) return;
    event.preventDefault();
    onSeek(Math.min(Math.max(to, span.fromMs), span.toMs));
  };

  // The tooltip: what the pointer is over, else the focused bar, else the slider's playhead.
  const context = { t, clock, zones };
  const clamp = (ms: number, from: number, to: number) => Math.min(Math.max(ms, from), to);
  const trackOf = (key: string) => series.tracks.find((track) => trackKey(track) === key);
  let tip: { at: number; words: StripTip } | null = null;
  if (hover !== null) {
    const ms = timeAlong(span, hover.at);
    const track = hover.track === null ? undefined : trackOf(hover.track);
    if (hover.lane !== 'tracks') {
      tip = { at: hover.at, words: momentTip(hover.lane, series, ms, context) };
    } else if (track !== undefined) {
      tip = { at: hover.at, words: trackTip(track, ms, context) };
    }
  } else if (focusedBar !== null) {
    const track = trackOf(focusedBar);
    const bar = layout.tracks.find((one) => one.key === focusedBar);
    if (track !== undefined && bar !== undefined) {
      const ms = clamp(playheadMs, track.fromMs, track.toMs);
      tip = { at: (bar.from + bar.to) / 2, words: trackTip(track, ms, context) };
    }
  } else if (sliderFocused) {
    const ms = clamp(playheadMs, span.fromMs, span.toMs);
    tip = { at: playhead, words: playheadTip(series, ms, context) };
  }
  const tipWords =
    tip === null
      ? ''
      : `${tip.words.heading}: ${tip.words.rows.map((row) => `${row.name} ${row.value}`).join(', ')}`;
  const tipAt = tip?.at ?? null;

  // Beside its moment, inside the drawing's box, once its width is known.
  useLayoutEffect(() => {
    const element = tipRef.current;
    const box = acrossRef.current;
    if (!element || !box || tipAt === null) return;
    const width = box.clientWidth;
    element.style.left = `${String(tooltipLeft(tipAt * width, element.offsetWidth, width))}px`;
  }, [tipAt, tipWords]);

  const onPointerMove = (event: PointerEvent<HTMLDivElement>) => {
    const target = event.target instanceof Element ? event.target : null;
    const lane = target?.closest<HTMLElement>('[data-lane]');
    const name = lane?.dataset.lane ?? '';
    if (!lane || !HOVER_LANES.includes(name)) {
      setHover(null);
      return;
    }
    const rect = lane.getBoundingClientRect();
    if (rect.width <= 0) return;
    const at = Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width));
    const track = target?.closest<HTMLElement>('[data-track-key]')?.dataset.trackKey ?? null;
    setHover({ lane: name as Hover['lane'], at, track });
  };

  // A tap on a lane seeks; Enter or Space on a bar goes to the track's first moment.
  const onLaneClick = (event: MouseEvent<HTMLDivElement>) => {
    const target = event.target instanceof Element ? event.target : null;
    const lane = target?.closest('[data-lane]');
    if (!lane) return;
    const key = target?.closest<HTMLElement>('[data-track-key]')?.dataset.trackKey;
    const track = key === undefined ? undefined : trackOf(key);
    if (event.detail === 0 && track !== undefined) {
      onSeek(clamp(track.fromMs, span.fromMs, span.toMs));
      return;
    }
    const rect = lane.getBoundingClientRect();
    if (rect.width <= 0) return;
    onSeek(timeAlong(span, (event.clientX - rect.left) / rect.width));
  };

  return (
    // The lanes take the pointer and the tap; the slider over them is the keyboard's.
    // eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/no-static-element-interactions
    <div
      className={styles.strip}
      style={{ '--replay-track-rows': Math.max(1, layout.trackRows) } as CSSProperties}
      onPointerMove={onPointerMove}
      onPointerLeave={() => {
        setHover(null);
      }}
      onClick={onLaneClick}
    >
      <StripLanes
        layout={layout}
        described={focusedBar === null ? null : { key: focusedBar, id: tipId }}
        onBarFocus={setFocusedBar}
      />

      {/* Across every lane: the stretches with no footage, the playhead, and the press that seeks. */}
      <div
        ref={acrossRef}
        className={styles.across}
        role="slider"
        tabIndex={0}
        aria-describedby={sliderFocused ? tipId : undefined}
        aria-label={t('analysisReplay.strip.name')}
        aria-valuemin={0}
        aria-valuemax={Math.round(length / 1000)}
        aria-valuenow={seconds}
        aria-valuetext={t('analysisReplay.strip.at', { seconds })}
        onClick={(event) => {
          const rect = event.currentTarget.getBoundingClientRect();
          if (rect.width <= 0) return;
          onSeek(timeAlong(span, (event.clientX - rect.left) / rect.width));
        }}
        onKeyDown={onKeyDown}
        onFocus={() => {
          setSliderFocused(true);
        }}
        onBlur={() => {
          setSliderFocused(false);
        }}
      >
        <StripGaps gaps={layout.gaps} />
        <Playhead at={playhead} />
        {tip !== null && (
          <ChartTooltip ref={tipRef} heading={tip.words.heading} rows={tip.words.rows} />
        )}
      </div>
      {/* The tooltip's words for what has the keyboard, read out as the playhead moves. */}
      <div id={tipId} className="sr-only" aria-live={sliderFocused ? 'polite' : 'off'}>
        {focusedBar !== null || sliderFocused ? tipWords : ''}
      </div>
    </div>
  );
}
