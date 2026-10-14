import {
  memo,
  useEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
  type PointerEvent,
} from 'react';
import type { Drop, TimeRange } from '../api/types';
import { timeToX, toSpans, xToTime, type Span } from '../video/playbackSchedule';
import { dropCauseWords, QUALITY_WORDS } from './timelineWords';
import styles from './screens.module.css';
import { ZoneClock, tickStep } from './zoneClock';

const SECOND = 1000;
const MINUTE = 60 * SECOND;
/** A pointer that moved less than this between press and release clicked; more, it dragged. */
const DRAG_PIXELS = 4;
/** How much one wheel step zooms. */
const WHEEL_ZOOM = 0.0015;
/** The width the bar is drawn for until it is measured. */
const DEFAULT_WIDTH = 960;

export interface TimelineBarProps {
  label: string;
  fromMs: number;
  toMs: number;
  /** Where footage exists in the quality shown. */
  coverage: TimeRange[];
  /** Where only the other quality has footage. */
  otherCoverage?: TimeRange[];
  /** Footage that reached the recorder and was not stored, with why. */
  drops?: Drop[];
  /** The moment being played, or the last one picked: where the cursor is drawn and the keys step from. */
  cursorMs?: number;
  /**
   * The value told to a screen reader, when it is not the cursor: the moment last picked. A
   * playing cursor moves four times a second, and a focused slider whose value text changes
   * that often is read out without end.
   */
  valueMs?: number;
  /** Now: what lies after it is the future and is shown as such. */
  nowMs?: number;
  /** The zone times are told in; the browser's own by default. */
  timeZone?: string;
  /** Words about the moment the cursor is at, after its time, for a screen reader ("not recorded"). */
  describe?: (timeMs: number) => string | null;
  onPick: (timeMs: number) => void;
  /** Asks for another stretch of time: zoom and pan. Without it the bar neither zooms nor pans. */
  onZoom?: (factor: number, anchorMs: number) => void;
  onPan?: (deltaMs: number) => void;
}

interface Layer {
  coverage: Span[];
  other: Span[];
  drops: { drop: Drop; span: Span }[];
}

const percent = (timeMs: number, fromMs: number, toMs: number) =>
  `${timeToX(timeMs, fromMs, toMs, 100)}%`;

function place(span: Span, fromMs: number, toMs: number) {
  const left = timeToX(span.startMs, fromMs, toMs, 100);
  const right = timeToX(span.endMs, fromMs, toMs, 100);
  return { left: `${left}%`, width: `${Math.max(0, right - left)}%` };
}

/** What the bar draws of the footage; it changes with the view, not with every move of the cursor. */
const Footage = memo(function Footage({
  layer,
  fromMs,
  toMs,
  clock,
}: {
  layer: Layer;
  fromMs: number;
  toMs: number;
  clock: ZoneClock;
}) {
  const visible = (span: Span) => span.endMs > fromMs && span.startMs < toMs;
  return (
    <>
      {layer.coverage.filter(visible).map((span) => (
        <span
          key={`c${span.startMs}`}
          data-testid="coverage"
          className={styles.timelineCoverage}
          style={place(span, fromMs, toMs)}
        />
      ))}
      {layer.other.filter(visible).map((span) => (
        <span
          key={`o${span.startMs}`}
          data-testid="other-quality"
          className={styles.timelineOther}
          style={place(span, fromMs, toMs)}
        />
      ))}
      {layer.drops
        .filter(({ span }) => visible(span))
        .map(({ drop, span }) => (
          <span
            key={`d${drop.role}${span.startMs}`}
            data-testid="drop"
            title={`Footage lost: ${dropCauseWords(drop.cause)} (${QUALITY_WORDS[drop.role]} quality, ${clock.clock(span.startMs)} to ${clock.clock(span.endMs)})`}
            className={styles.timelineDrop}
            style={place(span, fromMs, toMs)}
          />
        ))}
    </>
  );
});

/**
 * A stretch of time as a bar: filled where footage exists, striped where it was lost (with why
 * in its title), empty where nothing was recorded. A click or a tap picks a moment; a drag pans,
 * two fingers or the wheel zoom. From the keyboard it is a slider whose value is the time: the
 * arrows move by ten seconds (a minute with Shift), Page Up and Page Down by ten minutes, Home
 * and End go to the ends, + and − zoom.
 */
export function TimelineBar({
  label,
  fromMs,
  toMs,
  coverage,
  otherCoverage = [],
  drops = [],
  cursorMs,
  valueMs,
  nowMs,
  timeZone,
  describe,
  onPick,
  onZoom,
  onPan,
}: TimelineBarProps) {
  const bar = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(DEFAULT_WIDTH);
  const clock = useMemo(() => new ZoneClock(timeZone), [timeZone]);
  const value = Math.min(toMs, Math.max(fromMs, cursorMs ?? toMs));
  const told = Math.min(toMs, Math.max(fromMs, valueMs ?? value));
  const pointers = useRef(new Map<number, number>());
  const gesture = useRef<{ startX: number; lastX: number; moved: boolean; pinch: number | null }>({
    startX: 0,
    lastX: 0,
    moved: false,
    pinch: null,
  });

  useEffect(() => {
    const node = bar.current;
    if (!node || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver((entries) => {
      const measured = entries.at(-1)?.contentRect.width;
      if (measured) setWidth(measured);
    });
    observer.observe(node);
    return () => {
      observer.disconnect();
    };
  }, []);

  // React listens to the wheel passively; zooming must keep the page from scrolling.
  const zoomRef = useRef({ onZoom, onPan, fromMs, toMs });
  useEffect(() => {
    zoomRef.current = { onZoom, onPan, fromMs, toMs };
  });
  useEffect(() => {
    const node = bar.current;
    if (!node) return;
    const onWheel = (event: WheelEvent) => {
      const { onZoom: zoom, onPan: pan, fromMs: from, toMs: to } = zoomRef.current;
      if (!zoom && !pan) return;
      event.preventDefault();
      const box = node.getBoundingClientRect();
      if (Math.abs(event.deltaX) > Math.abs(event.deltaY)) {
        pan?.((event.deltaX / Math.max(1, box.width)) * (to - from));
      } else {
        zoom?.(
          Math.exp(event.deltaY * WHEEL_ZOOM),
          xToTime(event.clientX - box.left, from, to, box.width),
        );
      }
    };
    node.addEventListener('wheel', onWheel, { passive: false });
    return () => {
      node.removeEventListener('wheel', onWheel);
    };
  }, []);

  const layer = useMemo<Layer>(
    () => ({
      coverage: toSpans(coverage),
      other: toSpans(otherCoverage),
      drops: drops.flatMap((drop) => {
        const [span] = toSpans([drop]);
        return span ? [{ drop, span }] : [];
      }),
    }),
    [coverage, otherCoverage, drops],
  );

  const step = tickStep(toMs - fromMs, width);
  const ticks = useMemo(
    () =>
      clock.ticks(fromMs, toMs, step).map((tick) => ({ tick, text: clock.tickLabel(tick, step) })),
    [clock, fromMs, toMs, step],
  );

  const timeAt = (clientX: number) => {
    const box = bar.current?.getBoundingClientRect();
    return box ? xToTime(clientX - box.left, fromMs, toMs, box.width) : fromMs;
  };

  function onPointerDown(event: PointerEvent<HTMLDivElement>) {
    // jsdom has no pointer capture; a browser has.
    (event.currentTarget as Partial<Pick<Element, 'setPointerCapture'>>).setPointerCapture?.(
      event.pointerId,
    );
    pointers.current.set(event.pointerId, event.clientX);
    const g = gesture.current;
    if (pointers.current.size === 1) {
      g.startX = event.clientX;
      g.lastX = event.clientX;
      g.moved = false;
      g.pinch = null;
    } else if (pointers.current.size === 2) {
      const [a = 0, b = 0] = [...pointers.current.values()];
      g.pinch = Math.abs(a - b);
      g.moved = true;
    }
  }

  function onPointerMove(event: PointerEvent<HTMLDivElement>) {
    if (!pointers.current.has(event.pointerId)) return;
    pointers.current.set(event.pointerId, event.clientX);
    const g = gesture.current;
    const box = event.currentTarget.getBoundingClientRect();
    const span = toMs - fromMs;
    if (pointers.current.size >= 2 && g.pinch !== null) {
      const [a = 0, b = 0] = [...pointers.current.values()];
      const distance = Math.abs(a - b);
      if (g.pinch > 0 && distance > 0 && onZoom) {
        onZoom(g.pinch / distance, xToTime((a + b) / 2 - box.left, fromMs, toMs, box.width));
      }
      g.pinch = distance;
      return;
    }
    if (!g.moved && Math.abs(event.clientX - g.startX) < DRAG_PIXELS) return;
    g.moved = true;
    if (onPan && box.width > 0) onPan((-(event.clientX - g.lastX) / box.width) * span);
    g.lastX = event.clientX;
  }

  function onPointerUp(event: PointerEvent<HTMLDivElement>) {
    if (!pointers.current.has(event.pointerId)) return;
    const single = pointers.current.size === 1;
    pointers.current.delete(event.pointerId);
    if (single && !gesture.current.moved) onPick(timeAt(event.clientX));
  }

  function onPointerCancel(event: PointerEvent<HTMLDivElement>) {
    pointers.current.delete(event.pointerId);
  }

  function onKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    const small = event.shiftKey ? MINUTE : 10 * SECOND;
    const key = event.key;
    let next: number | null = null;
    if (key === 'ArrowRight' || key === 'ArrowUp') next = value + small;
    else if (key === 'ArrowLeft' || key === 'ArrowDown') next = value - small;
    else if (key === 'PageUp') next = value + 10 * MINUTE;
    else if (key === 'PageDown') next = value - 10 * MINUTE;
    else if (key === 'Home') next = fromMs;
    else if (key === 'End') next = toMs;
    else if ((key === '+' || key === '=') && onZoom) {
      event.preventDefault();
      onZoom(0.5, value);
      return;
    } else if ((key === '-' || key === '_') && onZoom) {
      event.preventDefault();
      onZoom(2, value);
      return;
    }
    if (next === null) return;
    event.preventDefault();
    // The arrows may leave the view: the screen moves the view along.
    onPick(next);
  }

  const said = describe?.(told);
  return (
    <div
      ref={bar}
      role="slider"
      tabIndex={0}
      aria-label={label}
      aria-valuemin={fromMs}
      aria-valuemax={toMs}
      aria-valuenow={told}
      aria-valuetext={said ? `${clock.full(told)}, ${said}` : clock.full(told)}
      className={styles.timelineBar}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={onPointerUp}
      onPointerCancel={onPointerCancel}
      onKeyDown={onKeyDown}
    >
      <Footage layer={layer} fromMs={fromMs} toMs={toMs} clock={clock} />
      {nowMs !== undefined && nowMs < toMs && (
        <span
          aria-hidden="true"
          className={styles.timelineFuture}
          style={{ left: percent(nowMs, fromMs, toMs), right: 0 }}
        />
      )}
      {ticks.map(({ tick, text }) => (
        <span
          key={tick}
          aria-hidden="true"
          className={styles.timelineTick}
          style={{ left: percent(tick, fromMs, toMs) }}
        >
          {text}
        </span>
      ))}
      {cursorMs !== undefined && cursorMs >= fromMs && cursorMs <= toMs && (
        <span
          aria-hidden="true"
          data-testid="cursor"
          className={styles.timelineCursor}
          style={{ left: percent(cursorMs, fromMs, toMs) }}
        />
      )}
    </div>
  );
}
