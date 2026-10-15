import { Minus, Plus } from 'lucide-react';
import {
  useEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
  type PointerEvent,
  type RefObject,
  type WheelEvent,
} from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import { Icon } from '../components/Icon';
import styles from './screens.module.css';
import { useNow } from './useNow';
import {
  DEFAULT_ZOOM,
  ZOOM_SPANS_MS,
  clampTop,
  keyStepMs,
  positionOf,
  rangeSpans,
  scaleLabels,
  showMoment,
  spanOf,
  timeAt,
  zoomBy,
  type ScaleView,
} from './timeScale';
import { ZoneClock } from './zoneClock';

/** What the scroller says when a moment in the past is picked: playback is not built yet. */
export const PLAYBACK_NOTE = 'Playback comes in a later version.';
/** A scale whose height cannot be measured (no layout) counts as this high. */
const FALLBACK_HEIGHT_PX = 600;
/** Coverage is asked for this long after the view stops moving. */
const COVERAGE_DELAY_MS = 300;
/** A pick this close to now is live. */
const LIVE_SNAP_PX = 6;
/** Room above and below the scale's ends, so that the pills and labels there are not cut. */
const SCALE_INSET_PX = 12;

const dateFormat = (timeZone: string) =>
  new Intl.DateTimeFormat('en-US', {
    timeZone,
    month: 'short',
    day: '2-digit',
    year: 'numeric',
  });

/** The height of an element, kept up to date where the browser can say it. */
function useHeight(element: RefObject<HTMLElement | null>): number {
  const [height, setHeight] = useState(0);
  useEffect(() => {
    const node = element.current;
    if (!node) return;
    // Told at once when observed, and at every change after.
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => {
      setHeight(node.clientHeight - 2 * SCALE_INSET_PX);
    });
    observer.observe(node);
    return () => {
      observer.disconnect();
    };
  }, [element]);
  return height > 0 ? height : FALLBACK_HEIGHT_PX;
}

/**
 * Where footage of the camera exists on the view, or null when the box does not say (it does
 * not serve coverage, or the call failed). A box that answers 404 for the route is not asked
 * again while the view is open.
 */
function useFootage(
  deviceId: string,
  fromMs: number,
  toMs: number,
): { fromMs: number; toMs: number }[] | null {
  const api = useApi();
  const [footage, setFootage] = useState<{
    deviceId: string;
    ranges: { fromMs: number; toMs: number }[];
  } | null>(null);
  const served = useRef(true);
  // Asked for in whole minutes, so that the ticking top does not ask again every second.
  const from = Math.floor(fromMs / 60_000) * 60_000;
  const to = Math.ceil(toMs / 60_000) * 60_000;
  useEffect(() => {
    if (!served.current) return;
    let current = true;
    const timer = setTimeout(() => {
      api
        .getCoverage(deviceId, {
          from: new Date(from).toISOString(),
          to: new Date(to).toISOString(),
        })
        .then(
          (coverage) => {
            if (!current) return;
            const ranges = coverage.streams.flatMap((stream) =>
              stream.ranges.map((range) => ({
                fromMs: Date.parse(range.start),
                toMs: Date.parse(range.end),
              })),
            );
            setFootage({ deviceId, ranges });
          },
          (error: unknown) => {
            if (!current) return;
            if (error instanceof ApiError && error.status === 404) served.current = false;
            setFootage(null);
          },
        );
    }, COVERAGE_DELAY_MS);
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [api, deviceId, from, to]);
  return footage !== null && footage.deviceId === deviceId ? footage.ranges : null;
}

export interface TimeScrollerProps {
  deviceId: string;
  /** The zone the labels are in; the browser's. */
  clock?: ZoneClock;
  /** Says a change in the page's polite region: that playback is not there yet. */
  announce?: (text: string) => void;
}

/**
 * The one-camera view's vertical time scroller: the date at the top, a zoom with − and +, the
 * LIVE pill, time labels down the side, the recorded footage as a bar where the box serves its
 * index, and the playhead as a pill with the exact time. It is one slider for the keyboard:
 * Up is later, Down earlier, Page Up and Page Down ten steps, End live, + and − zoom.
 *
 * Playback is not built yet: a moment in the past is shown on the playhead with a note that
 * says so, and the picture stays live.
 */
export function TimeScroller({ deviceId, clock: given, announce }: TimeScrollerProps) {
  /** Now, ticking: the top of the scale while it is live. */
  const now = useNow();
  const clock = useMemo(() => given ?? new ZoneClock(), [given]);
  const date = useMemo(() => dateFormat(clock.timeZone), [clock]);
  const scale = useRef<HTMLDivElement>(null);
  const height = useHeight(scale);
  const [zoom, setZoom] = useState(DEFAULT_ZOOM);
  /** The top of the scale, or null while it follows now. */
  const [top, setTop] = useState<number | null>(null);
  /** The moment picked in the past, or null for live. */
  const [picked, setPicked] = useState<number | null>(null);
  const dragging = useRef(false);

  const view: ScaleView = { topMs: top === null ? now : clampTop(top, now), zoom };
  const span = spanOf(view);
  const at = picked ?? now;
  const live = picked === null;
  const labels = scaleLabels(clock, view, height);
  const footage = useFootage(deviceId, view.topMs - span, view.topMs);
  const spans = footage === null ? [] : rangeSpans(footage, view, height);

  // Another camera starts live, at the same zoom.
  const [shownFor, setShownFor] = useState(deviceId);
  if (shownFor !== deviceId) {
    setShownFor(deviceId);
    setPicked(null);
    setTop(null);
  }

  const goLive = () => {
    setPicked(null);
    setTop(null);
  };
  /** Picks a moment and keeps it on the view. */
  const pick = (timeMs: number) => {
    if (timeMs >= now) {
      goLive();
      return;
    }
    // Said once on leaving live; the slider's value tells each moment after that.
    if (picked === null) announce?.(PLAYBACK_NOTE);
    setPicked(timeMs);
    const moved = showMoment(view, timeMs, now);
    if (moved !== view) setTop(moved.topMs >= now ? null : moved.topMs);
  };
  const zoomTo = (direction: -1 | 1) => {
    const next = zoomBy(view, direction, at, now);
    setZoom(next.zoom);
    setTop(live || next.topMs >= now ? null : next.topMs);
  };

  const pickAt = (event: PointerEvent<HTMLDivElement>) => {
    const box = event.currentTarget.getBoundingClientRect();
    const y = event.clientY - box.top - SCALE_INSET_PX;
    if (y <= LIVE_SNAP_PX && top === null) goLive();
    else pick(timeAt(y, view, height));
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const step = keyStepMs(view, height);
    const moves: Record<string, () => void> = {
      ArrowUp: () => {
        pick(at + step);
      },
      ArrowRight: () => {
        pick(at + step);
      },
      ArrowDown: () => {
        pick(at - step);
      },
      ArrowLeft: () => {
        pick(at - step);
      },
      PageUp: () => {
        pick(at + 10 * step);
      },
      PageDown: () => {
        pick(at - 10 * step);
      },
      End: goLive,
      Home: () => {
        pick(view.topMs - span);
      },
      '+': () => {
        zoomTo(-1);
      },
      '=': () => {
        zoomTo(-1);
      },
      '-': () => {
        zoomTo(1);
      },
    };
    const move = moves[event.key];
    if (!move) return;
    event.preventDefault();
    move();
  };

  const onWheel = (event: WheelEvent<HTMLDivElement>) => {
    // Down the scale is into the past, as on a page.
    const next = view.topMs - (event.deltaY / height) * span;
    setTop(next >= now ? null : next);
  };

  const playheadY = positionOf(at, view, height);
  const onScale = playheadY >= 0 && playheadY <= height;
  const valueText = live ? `Live, ${clock.clock(now)}` : clock.full(at);

  return (
    <section className={styles.scroller} aria-label="Time">
      <p className={styles.scrollerDate}>{date.format(at)}</p>
      <div className={styles.scrollerZoom} role="group" aria-label="Zoom">
        <button
          type="button"
          className={styles.scrollerZoomButton}
          aria-label="Zoom out"
          title="Zoom out"
          disabled={zoom >= ZOOM_SPANS_MS.length - 1}
          onClick={() => {
            zoomTo(1);
          }}
        >
          <Icon icon={Minus} size="sm" />
        </button>
        <span className={styles.scrollerZoomTrack} aria-hidden="true">
          <span
            className={styles.scrollerZoomFill}
            style={{
              width: `${(100 * (ZOOM_SPANS_MS.length - 1 - zoom)) / (ZOOM_SPANS_MS.length - 1)}%`,
            }}
          />
        </span>
        <button
          type="button"
          className={styles.scrollerZoomButton}
          aria-label="Zoom in"
          title="Zoom in"
          disabled={zoom <= 0}
          onClick={() => {
            zoomTo(-1);
          }}
        >
          <Icon icon={Plus} size="sm" />
        </button>
      </div>
      <button type="button" className={styles.scrollerLive} aria-pressed={live} onClick={goLive}>
        LIVE
      </button>
      <div
        ref={scale}
        className={styles.scrollerScale}
        role="slider"
        tabIndex={0}
        aria-label="Time on the scale"
        aria-orientation="vertical"
        aria-valuemin={Math.round(view.topMs - span)}
        aria-valuemax={Math.round(now)}
        aria-valuenow={Math.round(at)}
        aria-valuetext={valueText}
        data-live={live ? '' : undefined}
        onKeyDown={onKeyDown}
        onWheel={onWheel}
        onPointerDown={(event) => {
          dragging.current = true;
          try {
            event.currentTarget.setPointerCapture(event.pointerId);
          } catch {
            // Without pointer capture a drag ends at the edge of the scale.
          }
          event.currentTarget.focus();
          pickAt(event);
        }}
        onPointerMove={(event) => {
          if (dragging.current) pickAt(event);
        }}
        onPointerUp={() => {
          dragging.current = false;
        }}
        onPointerCancel={() => {
          dragging.current = false;
        }}
      >
        {spans.map((bar) => (
          <span
            key={`${bar.top}-${bar.height}`}
            className={styles.scrollerFootage}
            data-testid="footage"
            style={{ top: bar.top + SCALE_INSET_PX, height: bar.height }}
          />
        ))}
        {labels.map((label) => (
          <span
            key={label.timeMs}
            className={styles.scrollerLabel}
            data-day={label.day ? '' : undefined}
            style={{ top: label.y + SCALE_INSET_PX }}
            aria-hidden="true"
          >
            {label.text}
          </span>
        ))}
        {onScale && (
          <span
            className={styles.scrollerPlayhead}
            style={{ top: playheadY + SCALE_INSET_PX }}
            aria-hidden="true"
          >
            <span className={styles.scrollerPlayheadPill}>{clock.clock(at)}</span>
          </span>
        )}
      </div>
      {!live && <p className={styles.scrollerNote}>{PLAYBACK_NOTE}</p>}
      {footage !== null && <p className="sr-only">Recorded footage is drawn on the scale.</p>}
    </section>
  );
}
