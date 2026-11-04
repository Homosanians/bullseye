import {
  CalendarDays,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  ChevronUp,
  ZoomOut,
  ZoomIn,
} from 'lucide-react';
import {
  useContext,
  useId,
  useEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type HTMLAttributes,
  type KeyboardEvent,
  type PointerEvent,
  type ReactNode,
  type RefObject,
  type SyntheticEvent,
} from 'react';
import { createPortal } from 'react-dom';
import { useApi } from '../api/context';
import { useIndexingRecheck, useRecordingsIndexing } from './recordingsIndexing';
import { ApiError, type ApiClient } from '../api/client';
import {
  COVERAGE_MAX_RANGE_MS,
  type BoxEventModel,
  type Coverage,
  type StreamRole,
} from '../api/types';
import { DatePickerPopover } from '../components/DatePicker';
import { panelId, tabId, TabPanel, Tabs } from '../components/Tabs';
import { Icon } from '../components/Icon';
import { coverageFailed, coverageServed } from './coverageServed';
import { gridCoverageId, unionCoverage } from './gridCoverage';
import type { LoadedCoverage } from './nextFootage';
import { useTime, type TimeCell } from './playback';
import type { Neighbours } from './stepping';
import styles from './screens.module.css';
import {
  barAt,
  loadingAt,
  pillSide,
  prefetchWindow,
  skeletonBars,
  unloadedSpans,
} from './scrollerLoading';
import {
  VelocityTracker,
  clampWindow,
  edgeScroll,
  flickMoves,
  glideMs,
  handleTime,
  isTap,
  momentumDistance,
  momentumSpeed,
  panTop,
  pinchZoom,
  scrolledTop,
  takesHandle,
  wheelZoomLevels,
  zoomAround,
  type Bounds,
} from './scrollerGestures';
import {
  describeTrackAt,
  lostTicks,
  mergeSpans,
  qualitiesOf,
  trackBars,
  type ScrollerEvent,
} from './scrollerTrack';
import {
  DEFAULT_ZOOM,
  LABEL_MIN_ALONG_PX,
  LABEL_MIN_PX,
  ZOOM_SPANS_MS,
  clampTop,
  clampLevel,
  clampZoom,
  keyStepMs,
  minorTicks,
  positionOf,
  scaleLabels,
  showMoment,
  spanAt,
  spanOf,
  timeAt,
  easeLevel,
  zoomEaseMs,
  type ScaleView,
} from './timeScale';
import { useNow } from './useNow';
import { formatDateWords } from '../time/boxTime';
import { EventMarks, EventMarksMenu } from './timeline/EventMarks';
import { RangeLayer } from './timeline/RangeLayer';
import type { ClipRange, RangeMove } from './timeline/rangeSelect';
import { useDetections } from './timeline/useDetections';
import { useEventMarks, useMarkFilter, type EventMarks as MarkSet } from './timeline/useEventMarks';
import { DetectionList } from './timeline/DetectionList';
import { EventStrip, STRIP_THUMB_PX, thumbAlongPx, useStripPictures } from './timeline/EventStrip';
import pictureStyles from './timeline/eventPictures.module.css';
import { usePreRoll } from './timeline/usePreRoll';
import { useGridEventMarks } from './timeline/useGridEventMarks';
import { useOfflineBands } from './timeline/useOfflineBands';
import { layoutBands, OfflineBandFills, OfflineBandLabels } from './timeline/OfflineBands';
import offlineStyles from './timeline/offlineBands.module.css';
import { StageMenuSlotContext } from './timeline/stageMenuSlot';
import { ZoomSlider } from './timeline/ZoomSlider';
import { useDismiss } from './useDismiss';
import type { CameraNaming } from './timeline/cameraNaming';
import { readStripOpen, writeStripOpen } from './timeline/stripOpen';
import { useZoneClock } from './useZoneClock';
import type { ZoneClock } from './zoneClock';
import { LIVE_EDGE_SHARE_MS, useLiveFramesVersion, withLiveEdge } from './liveEdge';

/** A scale whose height cannot be measured (no layout) counts as this high. */
const FALLBACK_HEIGHT_PX = 600;
/** Coverage is asked for this long after the view stops moving. */
const COVERAGE_DELAY_MS = 300;
/** A pick this close to now is live. */
const LIVE_SNAP_PX = 6;
/** Room above and below the scale's ends, so that the pills and labels there are not cut. */
const SCALE_INSET_PX = 12;
/** Half the pill (`--size-badge`, 20 px), half a label (`--line-height-sm`, 16 px) and a little: closer, they meet. */
const PILL_LABEL_CLEAR_PX = (20 + 16) / 2 + 2;
/** Along a horizontal scale the playhead's pill is wide: it needs more room at the ends. */
const SCALE_INSET_ALONG_PX = 36;
/** A tick of lost footage is a pixel or two thin: a pointer this close to it is on it. */
const TICK_REACH_PX = 4;
/** A press held this long on the track, on touch, shows the hover pill (a phone has no hover). */
export const HOVER_HOLD_MS = 700;
/** The hover pill's length along a horizontal scale, as far as keeping clear of the playhead's pill goes. */
const HOVER_PILL_ALONG_PX = 96;
/** After the wheel moved the scale, a playing picture does not pull it back for this long. */
const WHEEL_HOLD_MS = 5000;

/**
 * The length of an element along the scale (its height, or its width when the scale lies on its
 * side), kept up to date where the browser can say it.
 */
function useHeight(element: RefObject<HTMLElement | null>, horizontal: boolean): number {
  const [height, setHeight] = useState(0);
  useEffect(() => {
    const node = element.current;
    if (!node) return;
    // Told at once when observed, and at every change after.
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => {
      setHeight(
        (horizontal ? node.clientWidth : node.clientHeight) -
          2 * (horizontal ? SCALE_INSET_ALONG_PX : SCALE_INSET_PX),
      );
    });
    observer.observe(node);
    return () => {
      observer.disconnect();
    };
  }, [element, horizontal]);
  return height > 0 ? height : FALLBACK_HEIGHT_PX;
}

/** A coverage call that failed is asked again after this long, doubling up to the longest. */
export const COVERAGE_RETRY_MS = 2_000;
export const COVERAGE_RETRY_MAX_MS = 30_000;

/** How long to wait before the retry that follows `failures` failures in a row (1 or more). */
export function coverageRetryDelay(failures: number): number {
  return Math.min(COVERAGE_RETRY_MS * 2 ** (failures - 1), COVERAGE_RETRY_MAX_MS);
}

/** A failure that asking again may mend: not a refusal of the request itself (4xx, but 408 and 429). */
function worthAskingAgain(error: unknown): boolean {
  if (!(error instanceof ApiError)) return true;
  return error.status < 400 || error.status >= 500 || error.status === 408 || error.status === 429;
}

/** The grid's scroller asks for this many cameras' coverage at once. */
export const COVERAGE_CONCURRENCY = 4;
/** No kinds the list has shown yet: one empty list, so the filter's events stay put. */
const NO_EVENTS: readonly BoxEventModel[] = [];
/** The grid with no cameras' marks chosen: one empty list, so the marks' key stays put. */ const NO_CAMERAS: readonly string[] =
  [];
/** An answer is reused this long: a camera added to the grid asks for itself only. */
export const COVERAGE_CACHE_MS = 60_000;

/** Runs `work` over `items`, at most `limit` at a time; settles each, in order, like `Promise.allSettled`. */
async function mapLimit<T, R>(
  items: readonly T[],
  limit: number,
  work: (item: T) => Promise<R>,
): Promise<PromiseSettledResult<R>[]> {
  const results = new Array<PromiseSettledResult<R>>(items.length);
  let next = 0;
  const worker = async () => {
    while (next < items.length) {
      const at = next;
      next += 1;
      const item = items[at] as T;
      try {
        results[at] = { status: 'fulfilled', value: await work(item) };
      } catch (reason: unknown) {
        results[at] = { status: 'rejected', reason };
      }
    }
  };
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, worker));
  return results;
}

/** Answers of one camera's coverage for one window, kept for a minute; a failure is not kept. */
export class CoverageCache {
  private readonly entries = new Map<string, { at: number; answer: Promise<Coverage> }>();

  get(key: string, fetch: () => Promise<Coverage>): Promise<Coverage> {
    const now = Date.now();
    const kept = this.entries.get(key);
    if (kept && now - kept.at < COVERAGE_CACHE_MS) return kept.answer;
    const answer = fetch();
    this.entries.set(key, { at: now, answer });
    answer.catch(() => {
      if (this.entries.get(key)?.answer === answer) this.entries.delete(key);
    });
    return answer;
  }
}

/** A camera the grid's scroller draws, with the streams it has. */
export interface CameraStreams {
  id: string;
  streams: readonly StreamRole[];
}

/**
 * One window of coverage: the camera's, or the cameras' as one (Task 68). The cameras are asked
 * together and one that fails leaves the others drawn; the answer is a failure only when every
 * camera's is.
 */
async function loadCoverage(
  api: ApiClient,
  key: string,
  cameras: readonly CameraStreams[] | undefined,
  fromMs: number,
  toMs: number,
  cache: CoverageCache,
): Promise<{ value: LoadedCoverage['value']; each?: LoadedCoverage[] }> {
  const range = { from: new Date(fromMs).toISOString(), to: new Date(toMs).toISOString() };
  if (cameras === undefined) return { value: await api.getCoverage(key, range) };
  const answers = await mapLimit(cameras, COVERAGE_CONCURRENCY, (camera) =>
    cache.get(`${camera.id}|${String(fromMs)}|${String(toMs)}`, () =>
      api.getCoverage(camera.id, range),
    ),
  );
  const got = answers.flatMap((answer, at) =>
    answer.status === 'fulfilled' && cameras[at]
      ? [{ camera: cameras[at], value: answer.value }]
      : [],
  );
  const failure = answers.find((answer) => answer.status === 'rejected');
  if (got.length === 0 && failure) throw failure.reason;
  return {
    value: unionCoverage(
      got.map(({ camera, value }) => ({ id: camera.id, roles: camera.streams, coverage: value })),
    ),
    each: got.map(({ camera, value }) => ({ deviceId: camera.id, fromMs, toMs, value })),
  };
}

/**
 * The coverage of the camera near the view (both streams, and the drops), or null when the box
 * does not say (it does not serve coverage, or the call failed). A box that does not serve the
 * route is not asked again while the page lives (coverageServed.ts).
 *
 * One window is held: the view and one view's length above and below it (scrollerLoading.ts),
 * so that scrolling by a screen asks for nothing. Asked again only when the view leaves it, and
 * the old window is kept until the new one arrives, so that what it holds is drawn at once:
 * `loaded` is that window, `loading` says another one is on its way.
 */
function useFootage(
  deviceId: string,
  cameras: readonly CameraStreams[] | undefined,
  view: ScaleView,
  nowMs: number,
  enabled: boolean,
): { loaded: LoadedCoverage | null; loading: boolean; failed: boolean } {
  const api = useApi();
  const cache = useRef(new CoverageCache());
  const camerasRef = useRef(cameras);
  useEffect(() => {
    camerasRef.current = cameras;
  });
  // While the recordings are indexed after a restart, each re-ask (and the end of it) has the
  // window asked for again, past the cache: older footage appears as the index finds it.
  const { generation } = useRecordingsIndexing();
  const [footageGeneration, setFootageGeneration] = useState(generation);
  useEffect(() => {
    cache.current = new CoverageCache();
  }, [generation]);
  const [footage, setFootage] = useState<LoadedCoverage | null>(null);
  // The window that failed, how many times in a row, and whether asking again is of any use.
  const [failure, setFailure] = useState<{ key: string; count: number; again: boolean } | null>(
    null,
  );
  const span = spanOf(view);
  // In whole minutes, so that the ticking top does not ask again every second. The widest view is
  // a day, and three of them are well inside the 31 days coverage answers; the bound holds it there.
  const visibleTo = Math.ceil(view.topMs / 60_000) * 60_000;
  const visibleFrom = Math.floor((view.topMs - span) / 60_000) * 60_000;
  const held =
    footage !== null &&
    footage.deviceId === deviceId &&
    footageGeneration === generation &&
    footage.fromMs <= visibleFrom &&
    footage.toMs >= visibleTo;
  const key = `${deviceId}:${String(visibleFrom)}:${String(visibleTo)}`;
  const served = coverageServed(api);
  const failures = failure?.key === key ? failure.count : 0;
  const giveUp = failure?.key === key && !failure.again;
  useEffect(() => {
    if (!served || held || !enabled || giveUp) return;
    let current = true;
    const wanted = prefetchWindow(
      { topMs: visibleTo, zoom: view.zoom },
      nowMs,
      COVERAGE_MAX_RANGE_MS,
    );
    const delay = failures === 0 ? COVERAGE_DELAY_MS : coverageRetryDelay(failures);
    const timer = setTimeout(() => {
      const askedMs = Date.now();
      loadCoverage(
        api,
        deviceId,
        camerasRef.current,
        wanted.fromMs,
        wanted.toMs,
        cache.current,
      ).then(
        (loadedWindow) => {
          if (current) {
            setFailure(null);
            setFootage({
              deviceId,
              fromMs: wanted.fromMs,
              toMs: wanted.toMs,
              askedMs,
              ...loadedWindow,
            });
            setFootageGeneration(generation);
          }
        },
        (error: unknown) => {
          if (!current) return;
          coverageFailed(api, error);
          // What was held stays drawn; the failure is told, and the window is asked for again
          // after a pause that grows (a quiet retry), unless the box refused the request itself.
          setFailure((last) => ({
            key,
            count: last?.key === key ? last.count + 1 : 1,
            again: worthAskingAgain(error),
          }));
        },
      );
    }, delay);
    return () => {
      current = false;
      clearTimeout(timer);
    };
    // `visibleTo` and `visibleFrom` are what `key` is made of; `nowMs` only bounds the window.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    api,
    deviceId,
    served,
    held,
    enabled,
    giveUp,
    failures,
    visibleFrom,
    visibleTo,
    view.zoom,
    generation,
  ]);
  const failed = served && enabled && !held && failure?.key === key;
  return {
    loaded: footage !== null && footage.deviceId === deviceId ? footage : null,
    loading: served && enabled && !held && !failed,
    failed,
  };
}

/**
 * Where the oldest footage of the camera (or of the cameras of the grid) starts, or null while it
 * is not known: the window is not scrolled much further back than that. Asked once the scroller
 * is touched, and not again for as long as the same cameras are shown.
 */
function useExtent(
  deviceIds: readonly string[],
  enabled: boolean,
): { oldestMs: number; newestMs: number } | null {
  const api = useApi();
  const [found, setFound] = useState<{
    key: string;
    extent: { oldestMs: number; newestMs: number } | null;
  } | null>(null);
  const key = deviceIds.join(',');
  const served = coverageServed(api);
  const asked = found?.key === key;
  useEffect(() => {
    if (!enabled || !served || asked) return;
    let current = true;
    void Promise.allSettled(deviceIds.map((id) => api.getFootageExtent(id))).then((answers) => {
      if (!current) return;
      const streams = answers.flatMap((answer) =>
        answer.status === 'fulfilled' ? answer.value.streams : [],
      );
      setFound({
        key,
        extent:
          streams.length === 0
            ? null
            : {
                oldestMs: Math.min(...streams.map((stream) => Date.parse(stream.start))),
                newestMs: Math.max(...streams.map((stream) => Date.parse(stream.end))),
              },
      });
    });
    return () => {
      current = false;
    };
    // `key` is what `deviceIds` is made of.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, key, enabled, served, asked]);
  return found !== null && asked ? found.extent : null;
}

/** Pixels per line of a wheel that reports lines (`deltaMode` 1), and per page (2). */
const WHEEL_LINE_PX = 16;
/** After the last Ctrl+wheel event this long, the zoom settles on the nearest of the levels. */
const WHEEL_SETTLE_MS = 200;

/** True where the viewer asks for less motion, or where nothing can be animated (a test's page). */
function prefersInstantZoom(): boolean {
  if (typeof requestAnimationFrame !== 'function' || typeof window.matchMedia !== 'function') {
    return true;
  }
  return window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

/**
 * A change of zoom under way: from the level drawn when it was last asked for to its target,
 * around a moment kept at its pixel (the pointer's, or the playhead's).
 */
class ZoomMotion {
  from = 0;
  target = 0;
  startedAt = 0;
  anchorMs = 0;
  anchorAlong = 0;
  /** The scale followed now when the zoom began: it follows it again if it reaches now. */
  followsNow = false;
  /** Cancels the next frame, while one is asked for. */
  stop: (() => void) | null = null;
  /** The wheel is still turning: the zoom settles on a level only when it stops. */
  idle: ReturnType<typeof setTimeout> | null = null;

  /** Changes what the motion is (it outlives the renders: a loop of frames reads it). */
  set(change: Partial<Omit<ZoomMotion, 'set' | 'cancel'>>): this {
    Object.assign(this, change);
    return this;
  }

  /** No frame and no rest of the wheel waits on this motion any more. */
  cancel(): void {
    this.stop?.();
    if (this.idle !== null) clearTimeout(this.idle);
    this.stop = null;
    this.idle = null;
  }
}

/**
 * The window gliding after the wheel (a mouse's notches, a trackpad's scroll): the top eases out
 * from where it is drawn to where the wheel has sent it, and each new delta moves the target on.
 */
class Glide {
  from = 0;
  target = 0;
  startedAt = 0;
  /** The scale followed now when the glide began: it follows it again if it reaches now. */
  followsNow = false;
  /**
   * The target was now when it was set: reached, the scale follows now even if now has ticked on
   * meanwhile (a glide of 240 ms crosses a tick of the 1 s clock a quarter of the time).
   */
  toNow = false;
  /** Cancels the next frame, while one is asked for. */
  stop: (() => void) | null = null;

  set(change: Partial<Omit<Glide, 'set' | 'cancel'>>): this {
    Object.assign(this, change);
    return this;
  }

  cancel(): void {
    this.stop?.();
    this.stop = null;
  }
}

/** A gesture on the track, from the press to the release. */
type Gesture =
  /** A press on the track that has not moved past the slop: a tap, or the start of a pan. */
  | {
      kind: 'pending';
      id: number;
      type: string;
      startAlong: number;
      startedAt: number;
      /** Where the press was on the screen: a tap is judged by the distance from it. */
      x: number;
      y: number;
    }
  /** The track dragged: the window follows the finger. */
  | {
      kind: 'pan';
      id: number;
      type: string;
      startAlong: number;
      startTop: number;
      lastTop: number;
      velocity: VelocityTracker;
    }
  /** The handle (the playhead) taken: it follows the finger, and at the ends the window scrolls. */
  | {
      kind: 'handle';
      id: number;
      type: string;
      x: number;
      y: number;
      /** Where the playhead is from the finger, along the track, when it was taken. */
      offset: number;
      startAlong: number;
      along: number;
      /** The same, from the end of the element (the edge zones are measured from it). */
      rawAlong: number;
      moved: boolean;
      /** The top while the window scrolls by itself. */
      top: number | null;
      /** The scale was following now (live) when the handle was taken. */
      followsNow: boolean;
    }
  /** Two fingers on the track: the zoom, around the middle between them. */
  | {
      kind: 'pinch';
      ids: [number, number];
      startDistance: number;
      startZoom: number;
      anchorMs: number;
      /** The middle between the fingers, along the scale, when they last moved: the settle keeps it. */
      middle: number;
    };

/** The time of a frame or a pointer event, in milliseconds (a function of its own: read when a gesture moves, never when drawing). */
const frameClock = (): number => performance.now();

/** How far a pointer is from where its press began, on the screen (both ways, not along the scale only). */
function pressDistance(
  press: { x: number; y: number },
  event: { clientX: number; clientY: number },
): number {
  // A pointer event without a position (a test's) counts as not having moved on that axis.
  const along = (value: number) => (Number.isFinite(value) ? value : 0);
  return Math.hypot(along(event.clientX) - along(press.x), along(event.clientY) - along(press.y));
}

/** How far apart two pointers are, in pixels. */
const apart = (first: { x: number; y: number }, second: { x: number; y: number }) =>
  Math.hypot(first.x - second.x, first.y - second.y);

/** Runs `work` at the next frame (a timer where the page has no frames, as in a test). */
function nextFrame(work: () => void): () => void {
  if (typeof requestAnimationFrame === 'function') {
    const handle = requestAnimationFrame(work);
    return () => {
      cancelAnimationFrame(handle);
    };
  }
  const handle = setTimeout(work, 16);
  return () => {
    clearTimeout(handle);
  };
}

/** The picture's time in Playback; null (or missing) while the view is live. */
export interface ScrollerPlayback {
  /** The wall-clock time of the picture on screen. */
  time: TimeCell;
  /** The moment the address asks for: where the marker stands until the picture has a time. */
  at: number;
}

/**
 * What the gap chip says: the nearest footage, later if there is any, else before. The chip shows
 * the short `words`; the accessible name adds that there is no footage. A jump to "previous"
 * lands in the last seconds before the earlier footage ends (`previous`, as the N and P keys do),
 * so that it plays a while; the time it names is that footage's end.
 */
function gapChipWords(
  clock: ZoneClock,
  neighbours: Pick<Neighbours, 'next' | 'previous' | 'previousEnd'>,
): { words: string; name: string; to: number } | null {
  if (neighbours.next != null) {
    const words = `next ${clock.minute(neighbours.next)}`;
    return { words, name: `No footage · ${words}`, to: neighbours.next };
  }
  if (neighbours.previous != null && neighbours.previousEnd != null) {
    const words = `previous ${clock.minute(neighbours.previousEnd)}`;
    return { words, name: `No footage · ${words}`, to: neighbours.previous };
  }
  return null;
}

/** Half the width of the playhead's pill and a margin: the chip on a scale on its side stays clear of it. */
const PILL_CLEAR_PX = 52;

/**
 * The moment is in a gap: a small chip on the scale next to the moment that says where the nearest
 * footage is and plays it when tapped. It is the scale's sibling (a button in a slider cannot be
 * reached), a press on it is never the scale's gesture, and it lies under the event marks and
 * clear of their column, so that a mark beside the gap stays tappable.
 */
/** Where the playhead lies when it is off the visible part of the scale; null while it is on it. */
export function playheadSide(
  along: number,
  length: number,
  horizontal: boolean,
): 'above' | 'below' | 'right' | 'left' | null {
  if (along >= 0 && along <= length) return null;
  // Along runs from the later end: the top of a standing scale, the right of one on its side.
  if (horizontal) return along < 0 ? 'right' : 'left';
  return along < 0 ? 'above' : 'below';
}

const SIDE_WORDS = { above: 'above', below: 'below', right: 'to the right', left: 'to the left' };
const SIDE_ICONS = { above: ChevronUp, below: ChevronDown, right: ChevronRight, left: ChevronLeft };

/**
 * The playhead scrolled out of what the scale shows: a compact pill in its
 * colour pinned at the edge it lies beyond, with a chevron its way and the playing time. A press
 * (or Enter) glides the view back to it. It is over the scale, clear of the zoom and LIVE.
 */
function PlayheadPill({
  side,
  time,
  onGo,
}: {
  side: 'above' | 'below' | 'right' | 'left';
  time: string;
  onGo: () => void;
}) {
  return (
    <button
      type="button"
      className={styles.scrollerPlayheadAway}
      data-side={side}
      data-testid="playhead-away"
      aria-label={`Playhead at ${time}, ${SIDE_WORDS[side]}. Go to playhead`}
      onPointerDown={(event) => {
        // Its own press: not a gesture of the scale under it.
        event.stopPropagation();
      }}
      onClick={onGo}
    >
      <Icon icon={SIDE_ICONS[side]} size="sm" />
      <span className={styles.scrollerPlayheadAwayTime}>{time}</span>
    </button>
  );
}

function GapChip({
  words,
  name,
  title,
  along,
  length,
  horizontal,
  marks,
  onClick,
}: {
  words: string;
  name: string;
  title: string;
  /** Pixels from the top (from the now end, on its side) of the moment, in the host's box. */
  along: number;
  length: number;
  horizontal: boolean;
  /** The scale has event marks, which keep the edge. */
  marks: boolean;
  onClick: () => void;
}) {
  // Past the middle the chip goes the other way, so that it stays on the scale.
  const flip = along > length / 2;
  const stop = (event: { stopPropagation: () => void }) => {
    event.stopPropagation();
  };
  // On its side the chip lies in the row of the pill, a pill's half width off the playhead; the
  // far end of its reach is clamped to the scale by the side it takes.
  const beside = horizontal ? (flip ? along - PILL_CLEAR_PX : along + PILL_CLEAR_PX) : along;
  return (
    <button
      type="button"
      className={styles.scrollerGapChip}
      data-testid="gap-chip"
      data-flip={flip ? '' : undefined}
      data-marks={marks ? '' : undefined}
      style={
        horizontal
          ? { right: Math.max(0, beside), maxWidth: Math.max(0, length / 2 - PILL_CLEAR_PX) }
          : // The moment along the scale, for a phone's style sheet to clamp (`--gap-along`).
            ({ '--gap-along': `${String(beside)}px` } as CSSProperties)
      }
      aria-label={name}
      title={title}
      onPointerDown={stop}
      onPointerMove={stop}
      onPointerUp={stop}
      onClick={onClick}
    >
      {/* "next" and the time: one line, or two where a phone's column is narrow. */}
      <span className={styles.scrollerGapLead}>{words.slice(0, words.indexOf(' '))}</span>{' '}
      <span>{words.slice(words.indexOf(' ') + 1)}</span>
    </button>
  );
}

/** True when the event came from the element's own part of the page, not through a portal of it. */
function fromPage(event: SyntheticEvent<HTMLElement>): boolean {
  return !(event.target instanceof Node) || event.currentTarget.contains(event.target);
}

/**
 * The scale's pointer handlers, deaf to what a mark's popover (or sheet) is pressed with. The
 * popover is a portal, out of the scale in the page, but React bubbles its events through the
 * component tree all the same: a press on "Play from here" was a tap on the scale at the height
 * of the button, and played from that time instead of the event's.
 */
function onPageOnly<T extends HTMLAttributes<HTMLDivElement>>(handlers: T): T {
  const kept: Record<string, unknown> = {};
  for (const [name, handler] of Object.entries(handlers)) {
    kept[name] =
      typeof handler === 'function'
        ? (event: SyntheticEvent<HTMLDivElement>) => {
            if (fromPage(event))
              (handler as (event: SyntheticEvent<HTMLDivElement>) => void)(event);
          }
        : handler;
  }
  return kept as T;
}

/**
 * The scale has a host of its own, so that what lies over it (the gap chip, the back-to-now
 * button, and with event marks the marks) are the scale's siblings: a slider's children are
 * presentational, and a button in one cannot be reached. With marks the host also takes the
 * pointer, so that the marks and the scale share one gesture.
 */
function ScaleHost({
  on,
  hostRef,
  handlers,
  suppressClickRef,
  layer,
  over,
  children,
}: {
  on: boolean;
  hostRef: RefObject<HTMLDivElement | null>;
  /** The pointer handling of the scale: on the host, the marks and the scale share one gesture. */
  handlers: HTMLAttributes<HTMLDivElement>;
  /** A gesture that began on a mark moved: the click that follows it is not a tap on the mark. */
  suppressClickRef: RefObject<boolean>;
  layer: ReactNode;
  /** The buttons over the scale. */
  over: ReactNode;
  children: ReactNode;
}) {
  return (
    <div
      ref={hostRef}
      className={styles.scrollerScaleHost}
      {...(on ? onPageOnly(handlers) : {})}
      onClickCapture={
        on
          ? (event) => {
              // Only the click of a pointer: a key (Enter on a mark) has no position and is never swallowed.
              if (!suppressClickRef.current || event.detail === 0 || !fromPage(event)) return;
              suppressClickRef.current = false;
              event.stopPropagation();
              event.preventDefault();
            }
          : undefined
      }
    >
      {children}
      {on && layer}
      {over}
    </div>
  );
}

export interface TimeScrollerProps {
  deviceId: string;
  /**
   * The grid in Playback: the scroller draws these cameras' footage as one track, and the
   * quality shade is the best any of them has. `deviceId` then only names the scroller.
   */
  cameras?: readonly CameraStreams[];
  /** The streams the camera has: a camera with one is recorded in "both" qualities by it. */
  streams?: readonly StreamRole[];
  /** The zone the labels are in; the browser's. */
  clock?: ZoneClock;
  /**
   * The moment the picture was paused at, or null while it plays. The playhead holds there,
   * the scroller is not live, and LIVE (or End) plays again through `onLive`.
   */
  heldAt?: number | null;
  /** Playback: the marker follows the picture. Without it, the view is live. */
  playback?: ScrollerPlayback | null;
  /** A moment in the past was picked (released, or a key pressed): play from there. */
  onPlayAt?: (timeMs: number) => void;
  /** Live again: the scroller left a picked moment or a pause. */
  onLive?: () => void;
  /**
   * Playback: the recordings around the moment. When the moment is in a gap, a small chip on the
   * scale says where the next footage starts (the previous one's end when nothing is later) and
   * plays it through `onJump`, or `onPlayAt`. The N and P keys are the player's, not the scroller's.
   */
  neighbours?: Pick<Neighbours, 'next' | 'previous' | 'previousEnd' | 'inGap'> | null;
  /** A jump to another recording: plays on, even from a pause. Without it, `onPlayAt`. */
  onJump?: (timeMs: number) => void;
  /** The zoom level, kept by the view so that it stays when another camera is picked. */
  zoom?: number;
  onZoom?: (zoom: number) => void;
  /** The coverage on the scale, for the view's control bar and the player's jumps. */
  onCoverage?: (loaded: LoadedCoverage | null) => void;
  /**
   * Events (Phase 2) draw as small dots in the lane beside the track, and as thumbnails at close
   * zoom. Nothing draws them yet: the lane is kept and this is the interface.
   */
  events?: readonly ScrollerEvent[];
  /**
   * The one-camera view: the camera's events (Task 39) are drawn as marks in the lane beside the
   * track, from the box and its events socket, with a legend and a filter in the header.
   */
  eventMarks?: boolean;
  /** The camera's name, for the words a mark opens. */
  cameraName?: string;
  /**
   * The grid's timeline (with `cameras`): the Alerts of these cameras as marks (View options
   * choose the cameras; null draws none), each named by `nameOf`, and a press on one (or its
   * picture) opens that camera at the event through `onOpen`.
   */
  gridMarks?: {
    cameraIds: readonly string[];
    nameOf: (cameraId: string) => string;
    onOpen: (cameraId: string, timeMs: number) => void;
    /**
     * The Alerts already read by the page (the phone's Live, which shows today's over the grid):
     * drawn from them, of `cameraIds`, with no search or socket of the scroller's own. The page
     * hears of the time shown through `onView`, so that its reading covers it.
     */
    shared?: MarkSet;
    onView?: (fromMs: number, toMs: number) => void;
  } | null;
  /**
   * The grid's standing scale on a wider screen (with `cameras`): the tabs of one camera's panel,
   * whose Detections lists the day's detections of every camera of the grid in one list (owner,
   * 2026-11-01), each row named by `nameOf`. A press opens that camera at the event through
   * `onOpen`, as a mark of the grid's timeline does. Whatever the timeline's marks show.
   */
  gridDetections?: {
    nameOf: (cameraId: string) => string;
    onOpen: (cameraId: string, timeMs: number) => void;
  } | null;
  /**
   * The scale lies on its side, as on a phone: later is at the right end, earlier to the left,
   * the same drag, tap and keys as the vertical one. The size of the box decides the rest.
   */
  horizontal?: boolean;
  /**
   * The event pictures are open until this browser closes them (a phone held upright, where the
   * standing scale has the width for them). Elsewhere they wait to be opened.
   */
  picturesByDefault?: boolean;
  /**
   * A phone held upright: LIVE at the top, one zoom button at the top right
   * (pinch zooms too) with a calendar button under it that opens the day picker (owner,
   * 2026-10-30), a round Live button over the scale's bottom right while not live, the event filter
   * in the bar's "⋯" (`StageMenuSlot`) and the pictures always open.
   */
  phone?: boolean;
  /**
   * While the handle is dragged in Playback: the moment it is at, for a preview of the picture
   * there (throttled by the receiver). Not called for a moment that is live.
   */
  onPreview?: (timeMs: number) => void;
  /** The drag of the handle ended without a seek (cancelled): the preview is over. */
  onPreviewCancel?: () => void;
  /**
   * A clip range is being selected (timeline/useRangeSelect.ts): its span and handles lie over
   * the scale, the window holds still unless moved, and leaving puts the window back.
   */
  range?: { value: ClipRange; onChange: (move: RangeMove) => void } | null;
}

/**
 * The one-camera view's vertical time scroller: the date at the top with a day picker, a zoom
 * with − and +, the LIVE pill (Back to live in Playback), time labels down the side, one quiet
 * track that says what is recorded, and the marker as a pill with the exact time. It is one
 * slider for the keyboard: Up is later, Down earlier, Page Up and Page Down ten steps, Home or
 * End live, + and − zoom.
 *
 * In Playback the marker is the picture's own time. While a pointer drags, the marker follows
 * the pointer, and on release the picture seeks.
 */
export function TimeScroller({
  deviceId,
  cameras,
  streams = ['main', 'sub'],
  clock: given,
  heldAt = null,
  playback = null,
  onPlayAt,
  onLive,
  neighbours = null,
  onJump,
  zoom: givenZoom,
  onZoom,
  onCoverage,
  events,
  eventMarks = false,
  cameraName,
  gridMarks = null,
  gridDetections = null,
  horizontal = false,
  picturesByDefault = false,
  phone = false,
  onPreview,
  onPreviewCancel,
  range = null,
}: TimeScrollerProps) {
  /** Now, ticking: the top of the scale while it is live. */
  const now = useNow();
  const boxClock = useZoneClock();
  const clock = given ?? boxClock;
  const scale = useRef<HTMLDivElement>(null);
  /** With event marks: the box that holds the scale and its marks, which takes the pointer and the wheel. */
  const host = useRef<HTMLDivElement>(null);
  /** The open strip of event pictures: it takes the wheel, a drag and a touch as the scale does. */
  const strip = useRef<HTMLDivElement>(null);
  /** A press began on a mark and has become a pan or a pinch: the click that ends it is not a tap. */
  const suppressClick = useRef(false);
  /** The press that began on a mark, until it is a tap (the mark opens) or a gesture. */
  const onMark = useRef<number | null>(null);
  /** The click that ends a gesture that began on a mark comes at once; after that none is swallowed. */
  const releaseClick = () => {
    setTimeout(() => {
      suppressClick.current = false;
    }, 100);
  };
  /** Takes the pointer for the scale, so that a gesture goes on past the edge of what it began on. */
  const capture = (element: Element, pointerId: number) => {
    try {
      element.setPointerCapture(pointerId);
    } catch {
      // Without pointer capture a drag ends at the edge of the scale.
    }
  };
  const root = useRef<HTMLElement>(null);
  const dayButton = useRef<HTMLButtonElement>(null);
  const [choosing, setChoosing] = useState(false);
  const height = useHeight(scale, horizontal);
  const labelMin = horizontal ? LABEL_MIN_ALONG_PX : LABEL_MIN_PX;
  const inset = horizontal ? SCALE_INSET_ALONG_PX : SCALE_INSET_PX;
  /** Where a distance along the scale (from its now end) is drawn. */
  const place = (distance: number) =>
    horizontal ? { right: distance + inset } : { top: distance + inset };
  /** The place along the scale, from its now end, of the middle between two pointers. */
  const middleOf = (
    first: { x: number; y: number },
    second: { x: number; y: number },
    element: HTMLElement,
  ) => {
    // Over the strip the scale's own box measures: the strip lies along the same span.
    const box = (
      element === strip.current && host.current ? host.current : element
    ).getBoundingClientRect();
    const x = (first.x + second.x) / 2;
    const y = (first.y + second.y) / 2;
    return (horizontal ? box.right - x : y - box.top) - inset;
  };
  /** How far along the scale from its now end a pointer is. */
  const alongOf = (event: PointerEvent<HTMLDivElement>) => {
    const box = (
      event.currentTarget === strip.current && host.current ? host.current : event.currentTarget
    ).getBoundingClientRect();
    return horizontal ? box.right - event.clientX - inset : event.clientY - box.top - inset;
  };
  const [ownZoom, setOwnZoom] = useState(DEFAULT_ZOOM);
  const zoom = givenZoom ?? ownZoom;
  const setZoom = (next: number) => {
    setOwnZoom(next);
    onZoom?.(next);
  };
  /**
   * The zoom drawn while it moves (between two levels), or null when it is the settled one. It
   * is the scroller's own: the screen around it hears of a zoom only once it has settled, so
   * that the frames of an animation draw the scale and nothing else.
   */
  const [shownZoom, setShownZoom] = useState<number | null>(null);
  const level = shownZoom ?? zoom;
  /**
   * The top of the scale, or null while it follows now. It is a number whenever a moment is
   * picked, the picture is held or a recording plays, so that moment stays where it is.
   */
  const [top, setTop] = useState<number | null>(null);
  /** While a pointer drags: the moment under it, or live. The marker follows it. */
  const [drag, setDrag] = useState<number | 'live' | null>(null);
  const dragging = useRef<number | 'live' | null>(null);
  /** The gesture on the track now, and where each pointer on it is. */
  const gesture = useRef<Gesture | null>(null);
  const pointers = useRef(new Map<number, { x: number; y: number }>());
  /** The track is being panned (or a flick still carries it): the time at its centre is shown. */
  const [panning, setPanning] = useState(false);
  /** Stops what moves the window by itself: a flick, or the scrolling at an end. */
  const motion = useRef<{ stopFlick: (() => void) | null; stopEdge: (() => void) | null }>({
    stopFlick: null,
    stopEdge: null,
  });
  /** The zoom moving toward its target (the wheel, the buttons, the keys), or null. */
  const zoomMotion = useRef<ZoomMotion | null>(null);
  /** The window gliding after the wheel, or null. */
  const glide = useRef<Glide | null>(null);
  /** The pointer resting on the track: where, and the moment there. */
  const [hover, setHover] = useState<{ y: number } | null>(null);
  /** A finger held on the track: the pill shows while it is down. */
  const [held, setHeld] = useState(false);
  const rest = useRef<{ along: number; timer: ReturnType<typeof setTimeout> | null }>({
    along: 0,
    timer: null,
  });
  /** Starts the count of a touch held at `along`; `then` runs when it is over. */
  const startRest = (along: number, then: () => void) => {
    if (rest.current.timer !== null) clearTimeout(rest.current.timer);
    rest.current = { along, timer: setTimeout(then, HOVER_HOLD_MS) };
  };
  const endRest = () => {
    if (rest.current.timer !== null) clearTimeout(rest.current.timer);
    rest.current.timer = null;
  };
  useEffect(
    () => () => {
      if (rest.current.timer !== null) clearTimeout(rest.current.timer);
    },
    [],
  );
  /** When the wheel last moved the scale. */
  const [wheeledAt, setWheeledAt] = useState(0);
  /** How many times the scale was moved by hand: each move closes the events window. */
  const [handMoves, setHandMoves] = useState(0);
  /** The scale moved by hand (the wheel, a pan, a flick, a pinch, the scroll bar). */
  const movedByHand = (at: number) => {
    setWheeledAt(at);
    setHandMoves((count) => count + 1);
  };

  const cellTime = useTime(playback?.time);
  const playbackAt = playback === null ? null : (cellTime ?? playback.at);

  // A pause holds the scale where it is; playing again lets it follow now. That is on purpose,
  // and the same as LIVE: live means the scale shows now at its top.
  const [heldSeen, setHeldSeen] = useState<number | null>(heldAt);
  if (heldSeen !== heldAt) {
    setHeldSeen(heldAt);
    if (heldAt !== null && top === null) setTop(now);
    if (heldAt === null && playbackAt === null) setTop(null);
  }

  // The scale follows the picture: it moves to keep the marker in view, unless the wheel moved
  // it a moment ago or a pointer is dragging. Back in live, it follows now again.
  // While a clip range is selected the window holds still: a handle's preview moves the picture,
  // and the scale must not run after it.
  const rangeOn = range !== null;
  const [followed, setFollowed] = useState<number | null>(null);
  if (playbackAt !== followed) {
    setFollowed(playbackAt);
    if (playbackAt !== null) {
      if (drag === null && !panning && !rangeOn && now - wheeledAt >= WHEEL_HOLD_MS) {
        const base = clampTop(top ?? now, now);
        setTop(showMoment({ topMs: base, zoom: level }, playbackAt, now).topMs);
      } else if (top === null) {
        setTop(now);
      }
    } else if (followed !== null && heldAt === null) {
      setTop(null);
    }
  }

  // A range begins: the window is kept to be put back, and is held where it is (not following
  // now), with the whole span in it. The range ends: the window is where it was.
  const [rangeFrom, setRangeFrom] = useState<{ top: number | null } | null>(null);
  if (range !== null && rangeFrom === null) {
    setRangeFrom({ top });
    // The span in the middle of the window.
    const middle = (range.value.startMs + range.value.endMs) / 2;
    setTop(clampTop(middle + spanOf({ topMs: now, zoom: level }) / 2, now));
  } else if (range === null && rangeFrom !== null) {
    setRangeFrom(null);
    // The window as it was, with the playhead in it: a tap during the range may have moved it
    // (with the picture paused, nothing follows it there of itself).
    setTop(
      rangeFrom.top === null || playbackAt === null
        ? rangeFrom.top
        : showMoment({ topMs: clampTop(rangeFrom.top, now), zoom: level }, playbackAt, now).topMs,
    );
  }

  const view: ScaleView = { topMs: top === null ? now : clampTop(top, now), zoom: level };
  const span = spanOf(view);
  const dragAt = drag === null ? null : drag === 'live' ? now : drag;
  const at = dragAt ?? playbackAt ?? heldAt ?? now;
  const playing = playbackAt !== null;
  const live = !playing && heldAt === null && drag === null;
  const labels = scaleLabels(clock, view, height, labelMin);
  const minors = minorTicks(clock, view, height, labelMin);
  // The cameras of the grid are one key (not their list, which is new at every reading of the
  // devices), so that the window is asked for again only when a camera is added or removed.
  const footageKey =
    cameras === undefined ? deviceId : gridCoverageId(cameras.map((camera) => camera.id));
  // The coverage is asked for as soon as the scroller is shown, the grid's too (Task 78: a watched
  // grid with an empty track read as no footage at all; it is at most four calls at a time, and
  // kept for a minute). Only the oldest footage waits for a touch (a press, a key, the wheel, the
  // focus): it bounds how far back the window scrolls.
  const [touched, setTouched] = useState(false);
  const touch = () => {
    if (!touched) setTouched(true);
  };
  const extent = useExtent(
    cameras === undefined ? [deviceId] : cameras.map((camera) => camera.id),
    touched || playing,
  );
  const oldest = extent?.oldestMs ?? null;
  const bounds: Bounds = { nowMs: now, oldestMs: oldest, horizonMs: COVERAGE_MAX_RANGE_MS };
  /** What the loops of a gesture read: they outlive the render that started them. */
  const latest = useRef({ view, height, inset, bounds, now, live, playing, zoom, level, top });
  useEffect(() => {
    latest.current = { view, height, inset, bounds, now, live, playing, zoom, level, top };
  });
  const callbacks = useRef({ onPreview, onPreviewCancel, setZoom });
  useEffect(() => {
    callbacks.current = { onPreview, onPreviewCancel, setZoom };
  });
  const { loaded: answered, loading, failed } = useFootage(footageKey, cameras, view, now, true);
  // While a camera's live picture receives frames, its newest stretch runs on to now until the
  // box's next answer (liveEdge.ts). The grid's list of cameras is new at every render: it is read
  // by its key.
  const framesVersion = useLiveFramesVersion();
  // `footageKey` is what the cameras are.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const keptCameras = useMemo(() => cameras, [footageKey]);
  const loaded = useMemo(
    () => (answered === null ? null : withLiveEdge(answered, now, keptCameras)),
    // `framesVersion` says the frames heard changed.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [answered, now, framesVersion, keptCameras],
  );
  // The view around hears of it less often: a step of the live edge is no reason to draw it all.
  const shareStep = Math.floor(now / LIVE_EDGE_SHARE_MS);
  const handedOn = useMemo(
    () =>
      answered === null
        ? null
        : withLiveEdge(answered, shareStep * LIVE_EDGE_SHARE_MS, keptCameras),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [answered, shareStep, framesVersion, keptCameras],
  );
  // The index is the box's: one camera's list says whether it is whole (recordingsIndexing.ts).
  const { note: indexingNote } = useRecordingsIndexing();
  const asked = cameras === undefined ? { id: deviceId, streams } : cameras[0];
  const scrollerApi = useApi();
  useIndexingRecheck(scrollerApi, asked?.id ?? null, asked?.streams[0] ?? 'main');
  // The camera's events as marks: what the server shows this user. The grid's scroller (several
  // cameras on one track) marks their Alerts only, each named by its camera.
  const singleMarks = eventMarks && cameras === undefined;
  const gridMarksOn = cameras !== undefined && gridMarks !== null;
  const marksOn = singleMarks || gridMarksOn;
  const markFilter = useMarkFilter();
  const single = useEventMarks(deviceId, singleMarks, view.topMs - span, view.topMs);
  // Where Bullseye was down (every timeline) or this camera was disconnected (its own only); the
  // grid's scale is several cameras', so it has Bullseye's outages only.
  const offline = useOfflineBands(
    cameras === undefined ? deviceId : null,
    view.topMs - span,
    view.topMs,
  );
  const shared = gridMarks?.shared;
  const own = useGridEventMarks(
    gridMarks?.cameraIds ?? NO_CAMERAS,
    gridMarksOn && shared === undefined,
    view.topMs - span,
    view.topMs,
  );
  const sharedIds = gridMarks?.cameraIds;
  const grid = useMemo(
    () =>
      shared === undefined
        ? own
        : {
            ...shared,
            events: shared.events.filter(
              (event) => event.cameraId !== null && (sharedIds ?? []).includes(event.cameraId),
            ),
          },
    [shared, own, sharedIds],
  );
  // The page that reads the Alerts hears of the time shown, so that its reading covers it.
  const onView = gridMarks?.onView;
  useEffect(() => {
    onView?.(view.topMs - span, view.topMs);
  }, [onView, view.topMs, span]);
  const {
    events: cameraEvents,
    tooMany: marksTooMany,
    failed: marksFailed,
    loaded: marksLoaded,
  } = gridMarksOn ? grid : single;
  // The part of the view whose events are still on its way: a skeleton in the marks' lane, as the
  // coverage's. Not after a failed ask (it is asked again with the next change of the view).
  const marksWaiting = useMemo(
    () => (marksOn && !marksFailed ? unloadedSpans(view, marksLoaded, now) : []),
    // `view` is made of `top`, `zoom` and `now`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [marksOn, marksFailed, marksLoaded, top, level, now],
  );
  const shownEvents = useMemo(
    () => cameraEvents.filter(markFilter.shows),
    [cameraEvents, markFilter.shows],
  );
  // An event plays from its start less the camera's own pre-roll, as search plays it.
  const leadInMs = usePreRoll(deviceId, singleMarks);
  /** Who the marks name: the one camera, or on the grid each event's own. */
  const naming: CameraNaming =
    gridMarks === null
      ? (cameraName ?? deviceId)
      : (cameraId) => (cameraId === null ? '' : gridMarks.nameOf(cameraId));
  /** A mark's "Play from here", or its picture: this camera plays there, or the grid opens the event's. */
  const playEvent = (timeMs: number, event: BoxEventModel) => {
    if (gridMarksOn && event.cameraId !== null) {
      stopMotion();
      gridMarks.onOpen(event.cameraId, Math.round(timeMs));
      return;
    }
    pick(timeMs);
  };
  // The strip of event pictures beside (or under) the scale, remembered per browser.
  const [stripChosen, setStripChosen] = useState(() => readStripOpen(picturesByDefault));
  // On a phone held upright the pictures are the point of the scale: always open there. Every
  // standing scale on a wider screen has them too, one camera's and the grid's (
  // and 2026-11-03: "that hide arrow is no longer needed"); only a scale on its side keeps the choice.
  const picturesAlways = phone || !horizontal;
  const stripOpen = marksOn && (stripChosen || picturesAlways);
  // One camera's standing panel has two tabs: the scale, and its detections as
  // one list across days. The list's events are asked for only while it is open. The grid's
  // standing scale on a wider screen has the same two, its list every camera's.
  const gridTabs = cameras !== undefined && gridDetections !== null && !phone && !horizontal;
  const tabsOn = (singleMarks && !phone && !horizontal) || gridTabs;
  const tabsId = useId();
  const [tab, setTab] = useState<'timeline' | 'detections'>('timeline');
  const listing = tabsOn && tab === 'detections';
  /**
   * The day last picked in the calendar: the list scrolls to its label, and
   * keeps every other day. Back to live, it is forgotten.
   */
  const [listDay, setListDay] = useState<{ fromMs: number; toMs: number; seq: number } | null>(
    null,
  );
  const listedCameras = useMemo(
    () => (cameras === undefined ? deviceId : cameras.map((camera) => camera.id)),
    [cameras, deviceId],
  );
  // Read a page at a time, newest first and across days, as the list scrolls (a
  // busy day lists its detections and loads more, never "too many"; 2026-11-03: never cut per day);
  // the grid's cameras in one query.
  const dayEvents = useDetections(listedCameras, listing);
  // The kinds the list has shown stay in the filter after the tab is left (one event of each), so
  // that a kind the marks do not draw (the grid marks Alerts only) can still be hidden from it.
  // They are the cameras': another set of cameras starts afresh (the list is not a day's any more).
  const kindsKey =
    typeof listedCameras === 'string' ? listedCameras : [...listedCameras].sort().join(',');
  const [heldKinds, setHeldKinds] = useState<{
    key: string;
    events: readonly BoxEventModel[];
  }>({ key: kindsKey, events: [] });
  const listKinds = heldKinds.key === kindsKey ? heldKinds.events : NO_EVENTS;
  const unseenKinds = useMemo(() => {
    const known = new Set(listKinds.map((one) => `${one.source}|${one.kind}`));
    return dayEvents.events.filter((one) => {
      const key = `${one.source}|${one.kind}`;
      if (known.has(key)) return false;
      known.add(key);
      return true;
    });
  }, [listKinds, dayEvents.events]);
  if (heldKinds.key !== kindsKey || unseenKinds.length > 0) {
    setHeldKinds({ key: kindsKey, events: [...listKinds, ...unseenKinds] });
  }
  const menuEvents = useMemo(() => [...cameraEvents, ...listKinds], [cameraEvents, listKinds]);
  /** Who the list's rows name: the one camera, or on the grid each event's own. */
  const listNaming: CameraNaming = gridTabs
    ? (cameraId) => (cameraId === null ? '' : gridDetections.nameOf(cameraId))
    : (cameraName ?? deviceId);
  /** A row: this camera plays there, or the grid opens the event's camera there. */
  const playListed = (timeMs: number, event: BoxEventModel) => {
    if (gridTabs && event.cameraId !== null) {
      stopMotion();
      gridDetections.onOpen(event.cameraId, Math.round(timeMs));
      return;
    }
    playEvent(timeMs, event);
  };
  // The list keeps to the kinds the timeline's event filter shows, on every day.
  const showsKind = markFilter.shows;
  const dayList = useMemo(
    () => dayEvents.events.filter((event) => showsKind(event)),
    [dayEvents.events, showsKind],
  );
  // On a phone the pictures are bigger than the desktop's but no wider than `--size-phone-picture`, so that three or four show at
  // once on the short scale, as in his reference; never wider than the strip but its gutter, nor
  // smaller than the usual size. The overlap merge uses that size.
  const [phoneThumbPx, setPhoneThumbPx] = useState(STRIP_THUMB_PX);
  useEffect(() => {
    const node = strip.current;
    if (!phone || !stripOpen || !node || typeof ResizeObserver === 'undefined') return;
    // The style sheet's lengths (`--strip-gutter`, `--size-phone-picture`): measured on a probe as
    // wide as each, so no token (or calc) there is repeated here.
    const widthOf = (length: string) => {
      const probe = document.createElement('div');
      probe.style.cssText = `position:absolute;visibility:hidden;width:${length}`;
      node.append(probe);
      const px = probe.offsetWidth;
      probe.remove();
      return px;
    };
    const measure = () => {
      const room = node.clientWidth - widthOf('var(--strip-gutter)');
      const cap = widthOf('var(--size-phone-picture)') || room;
      setPhoneThumbPx(Math.round(Math.max(STRIP_THUMB_PX, Math.min(cap, room))));
    };
    measure();
    const watch = new ResizeObserver(measure);
    watch.observe(node);
    return () => {
      watch.disconnect();
    };
  }, [phone, stripOpen]);
  const thumbPx = phone ? phoneThumbPx : STRIP_THUMB_PX;
  // On a phone the scale is as wide as its widest label: the bar right beside the labels, whatever the clock. The longest of a
  // day's labels, held unseen in the scale, sets its width, so the width never moves with a pan.
  const widestLabel = useMemo(() => {
    if (!phone || horizontal) return null;
    const midnight = new Date().setHours(0, 0, 0, 0);
    let widest = clock.tickLabel(midnight, 1440);
    for (let hour = 0; hour < 24; hour += 1) {
      const text = clock.tickLabel(midnight + (hour * 60 + 55) * 60_000, 5);
      if (text.length > widest.length) widest = text;
    }
    return widest;
  }, [phone, horizontal, clock]);
  const qualities = useMemo(() => qualitiesOf(loaded?.value ?? null, streams), [loaded, streams]);
  /** Where there is footage in either quality: what a clip range has, and its hatched holes. */
  const footageSpans = useMemo(
    () => mergeSpans([...qualities.main, ...qualities.sub]),
    [qualities],
  );
  const known = useMemo(
    () => (loaded === null ? null : { fromMs: loaded.fromMs, toMs: loaded.toMs }),
    [loaded],
  );
  const bars = loaded === null ? [] : trackBars(qualities, view, height);
  const ticks = loaded === null ? [] : lostTicks(loaded.value.drops, view, height);
  // While another window is on its way, the parts of the view it does not hold are a skeleton.
  const unloaded = useMemo(
    () => (loading ? unloadedSpans(view, loaded, now) : []),
    // `view` is made of `top`, `zoom` and `now`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [loading, loaded, top, level, now],
  );
  const skeleton = skeletonBars(unloaded, view, height);

  useEffect(() => {
    onCoverage?.(handedOn);
  }, [handedOn, onCoverage]);

  // Another camera starts live.
  const [shownFor, setShownFor] = useState(deviceId);
  if (shownFor !== deviceId) {
    setShownFor(deviceId);
    setDrag(null);
    setTop(null);
  }

  /** Stops a flick that still carries the window. */
  const stopFlick = () => {
    motion.current.stopFlick?.();
    motion.current.stopFlick = null;
    setPanning(false);
  };
  /** Stops the scrolling at an end of the track. */
  const stopEdge = () => {
    motion.current.stopEdge?.();
    motion.current.stopEdge = null;
  };
  /** Stops what carries the window along (a flick, an end's scrolling), not a zoom on its way. */
  const stopMoves = () => {
    stopFlick();
    stopEdge();
    stopGlide();
  };
  /** Whatever moves the window by itself yields to the viewer's next touch, key or wheel. */
  const stopMotion = () => {
    stopMoves();
    finishZoom();
  };
  useEffect(
    () => () => {
      motion.current.stopFlick?.();
      motion.current.stopEdge?.();
      zoomMotion.current?.cancel();
      glide.current?.cancel();
    },
    [],
  );

  const goLive = () => {
    setListDay(null);
    stopMotion();
    dragging.current = null;
    setDrag(null);
    setTop(null);
    onLive?.();
  };
  /** Plays from a moment in the past, and keeps the scale where the moment is. */
  const pick = (timeMs: number) => {
    if (timeMs >= now) {
      goLive();
      return;
    }
    stopMotion();
    setTop(clampTop(showMoment(view, timeMs, now).topMs, now));
    onPlayAt?.(Math.round(timeMs));
  };
  /** What the pointer is at: live near the top of a scale that follows now, else a moment. */
  const targetOf = (y: number): number | 'live' => {
    if (y <= LIVE_SNAP_PX && top === null && !playing) return 'live';
    const timeMs = timeAt(y, view, height);
    return timeMs >= now ? 'live' : timeMs;
  };

  /** The top to set for a window that is `next`: a live scale that reaches now follows it again. */
  const settleTop = (next: number, followsNow: boolean) => {
    setTop(followsNow && next >= latest.current.now ? null : next);
  };

  /** The window's glide stops where it is drawn: a press, a drag, a pick or a zoom takes over. */
  const stopGlide = () => {
    glide.current?.cancel();
    glide.current = null;
  };
  /**
   * The window glides to `target` from where it is drawn: eased out, so it slows down after the
   * wheel stops, or there at once for a viewer who asks for reduced motion.
   */
  const glideTo = (target: number, followsNow: boolean) => {
    const duration = glideMs(prefersInstantZoom());
    if (duration === 0) {
      stopGlide();
      settleTop(target, followsNow);
      return;
    }
    const moving = (glide.current ?? new Glide()).set({
      from: latest.current.view.topMs,
      target,
      startedAt: frameClock(),
      followsNow,
      toNow: followsNow && target >= latest.current.now,
    });
    glide.current = moving;
    if (moving.stop !== null) return;
    const frame = () => {
      moving.set({ stop: null });
      if (glide.current !== moving) return;
      const top = easeLevel(moving.from, moving.target, frameClock() - moving.startedAt, duration);
      const reached = top === moving.target;
      if (reached && moving.toNow) setTop(null);
      else settleTop(top, moving.followsNow);
      if (reached) {
        glide.current = null;
        return;
      }
      moving.set({ stop: nextFrame(frame) });
    };
    moving.set({ stop: nextFrame(frame) });
  };

  /** Draws the scale at zoom `at` (maybe between two levels), with the motion's anchor kept at its pixel. */
  const drawZoom = (at: number, moving: ZoomMotion) => {
    const here = latest.current;
    // From the window as it is drawn now, so that a pan or a pick made while the zoom eases
    // keeps its place: only the span changes, around the anchor's pixel. With the window as it
    // was left by the zoom, this is the anchor's time kept at its pixel.
    const level = clampLevel(at);
    const span = spanAt(level);
    const wanted =
      here.view.topMs +
      (moving.anchorAlong / Math.max(1, here.height)) * (span - spanOf(here.view));
    setShownZoom(level);
    settleTop(clampWindow(wanted, span, here.bounds), moving.followsNow);
  };
  /** The zoom has arrived on a level: the screen around is told, and the scale draws it as its own. */
  const commitZoom = (moving: ZoomMotion) => {
    moving.cancel();
    if (zoomMotion.current === moving) zoomMotion.current = null;
    const settled = clampZoom(moving.target);
    drawZoom(settled, moving);
    setShownZoom(null);
    if (settled !== latest.current.zoom) callbacks.current.setZoom(settled);
  };
  /**
   * Moves the drawn zoom toward the motion's target: eased over a few frames, or at once for a
   * viewer who asks for reduced motion. A new target (another wheel event) takes over from where
   * the zoom is drawn, so the motion never jumps.
   */
  const runZoom = (moving: ZoomMotion) => {
    const duration = zoomEaseMs(prefersInstantZoom());
    if (duration === 0) {
      moving.stop?.();
      moving.set({ stop: null });
      if (moving.idle === null) commitZoom(moving);
      else drawZoom(moving.target, moving);
      return;
    }
    if (moving.stop !== null) return;
    const frame = () => {
      moving.set({ stop: null });
      if (zoomMotion.current !== moving) return;
      const at = easeLevel(moving.from, moving.target, frameClock() - moving.startedAt, duration);
      if (at === moving.target && moving.idle === null) {
        commitZoom(moving);
        return;
      }
      drawZoom(at, moving);
      if (at !== moving.target) moving.set({ stop: nextFrame(frame) });
    };
    moving.set({ stop: nextFrame(frame) });
  };
  /** Aims the zoom at `target` from the level drawn now, keeping `anchorMs` at `anchorAlong`. */
  const aimZoom = (target: number, anchorMs: number, anchorAlong: number, followsNow: boolean) => {
    const moving = (zoomMotion.current ?? new ZoomMotion()).set({
      from: latest.current.level,
      target: clampLevel(target),
      startedAt: frameClock(),
      anchorMs,
      anchorAlong,
      followsNow,
    });
    zoomMotion.current = moving;
    return moving;
  };
  /**
   * The wheel has rested, or the fingers of a pinch have lifted: the zoom eases from where it is
   * drawn to the nearest level, and the screen around hears of it when it arrives.
   */
  const settleZoom = (moving: ZoomMotion) => {
    moving.set({
      idle: null,
      from: latest.current.level,
      target: clampZoom(moving.target),
      startedAt: frameClock(),
    });
    runZoom(moving);
  };
  /** A pinch takes the zoom where it is drawn: a zoom on its way stops there, without settling. */
  const holdZoom = () => {
    zoomMotion.current?.cancel();
    zoomMotion.current = null;
  };
  /** The pinch's fingers have lifted: it settles on a level, around the middle where they were. */
  const settlePinch = (pinch: { middle: number }) => {
    const here = latest.current;
    const anchorMs = timeAt(pinch.middle, here.view, here.height);
    settleZoom(aimZoom(here.level, anchorMs, pinch.middle, here.live));
  };
  /**
   * The viewer has taken the scale while a zoom was on its way: it goes no further than the
   * nearest level to where it is drawn, and eases there (no snap) without waiting for the wheel.
   */
  const finishZoom = () => {
    const moving = zoomMotion.current;
    if (moving === null) return;
    if (moving.idle !== null) clearTimeout(moving.idle);
    const drawn = latest.current.level;
    runZoom(
      moving.set({ idle: null, from: drawn, target: clampZoom(drawn), startedAt: frameClock() }),
    );
  };
  /** One level finer (-1) or coarser (+1), from the buttons or the keys, keeping the playhead where it is. */
  const zoomTo = (direction: number) => {
    const moving = zoomMotion.current;
    const base = moving === null ? zoom : clampZoom(moving.target);
    zoomToLevel(clampZoom(base + direction));
  };
  /** A level of the zoom slider: the same eased zoom as the buttons, anchored at the playhead. */
  const zoomToLevel = (level: number) => {
    stopMoves();
    const moving = zoomMotion.current;
    const base = moving === null ? zoom : clampZoom(moving.target);
    const target = clampZoom(level);
    if (target === base && moving === null) return;
    // A button's step does not wait for a wheel to rest.
    if (moving !== null && moving.idle !== null) {
      clearTimeout(moving.idle);
      moving.set({ idle: null });
    }
    const along = positionOf(at, view, height);
    runZoom(aimZoom(target, at, along, live && top === null));
  };

  /**
   * The marker follows the handle: the moment the handle is at on the window `on`, shown while it
   * is dragged and previewed in the picture. At or past now it is live.
   */
  const followHandle = (g: Extract<Gesture, { kind: 'handle' }>, on: ScaleView) => {
    const here = latest.current;
    const timeMs = handleTime(g.along, g.offset, on, here.height);
    const toLive = timeMs >= here.now || (g.followsNow && g.along + g.offset <= LIVE_SNAP_PX);
    const target = toLive ? 'live' : timeMs;
    dragging.current = target;
    setDrag(target);
    if (!toLive) callbacks.current.onPreview?.(Math.round(timeMs));
  };

  /** Scrolls the window by itself while the handle is held near an end of the track. */
  const scrollAtEdge = () => {
    if (motion.current.stopEdge !== null) return;
    let last = frameClock();
    const frame = () => {
      motion.current.stopEdge = null;
      const g = gesture.current;
      if (g?.kind !== 'handle' || !g.moved) return;
      const here = latest.current;
      const speed = edgeScroll(g.rawAlong, here.height + 2 * here.inset);
      if (speed === 0) return;
      const at = frameClock();
      const elapsed = Math.min(at - last, 100);
      last = at;
      const next = scrolledTop(
        g.top ?? here.view.topMs,
        speed,
        elapsed,
        here.view,
        here.height,
        here.bounds,
      );
      // The window is at an end already (now, or the oldest footage): nothing moves, and nothing
      // is asked for again. The next move of the pointer starts the loop again.
      if (next === (g.top ?? here.view.topMs)) return;
      g.top = next;
      settleTop(next, g.followsNow);
      followHandle(g, { topMs: next, zoom: here.view.zoom });
      motion.current.stopEdge = nextFrame(frame);
    };
    motion.current.stopEdge = nextFrame(frame);
  };

  /** The window goes on after a flick, slowing, until it is slow, or at now, or at the oldest footage. */
  const flick = (from: number, velocity: number, followsNow: boolean) => {
    const startedAt = frameClock();
    setPanning(true);
    const frame = () => {
      motion.current.stopFlick = null;
      const here = latest.current;
      const elapsed = frameClock() - startedAt;
      const span = spanOf(here.view);
      const wanted = from + (momentumDistance(velocity, elapsed) / here.height) * span;
      const next = clampWindow(wanted, span, here.bounds);
      settleTop(next, followsNow);
      movedByHand(here.now);
      if (!flickMoves(momentumSpeed(velocity, elapsed)) || next !== wanted) {
        setPanning(false);
        return;
      }
      motion.current.stopFlick = nextFrame(frame);
    };
    motion.current.stopFlick = nextFrame(frame);
  };

  /** Ends the gesture without a seek: the pointer was lost, or a second finger took over. */
  const cancelGesture = () => {
    const g = gesture.current;
    gesture.current = null;
    stopEdge();
    // A pinch lost on its way still settles on a level: the scale is never left between two.
    if (g?.kind === 'pinch') settlePinch(g);
    if (g?.kind === 'handle' && g.moved) callbacks.current.onPreviewCancel?.();
    dragging.current = null;
    setDrag(null);
    setPanning(false);
    endRest();
    setHeld(false);
    setHover(null);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    stopMotion();
    const step = keyStepMs(view, height, labelMin);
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
      Home: goLive,
      End: goLive,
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

  // The wheel moves the window; with Ctrl (also a trackpad's pinch) it zooms around the pointer.
  // A listener of its own, because React's is passive and could not stop the page from zooming.
  useEffect(() => {
    const node = host.current;
    if (!node) return;
    const onWheel = (event: WheelEvent) => {
      // Over the scale (and the strip of pictures beside it) the wheel is the scale's, whether or
      // not it can move on: never the page's.
      event.preventDefault();
      const here = latest.current;
      const lines = event.deltaMode === 1 ? WHEEL_LINE_PX : event.deltaMode === 2 ? here.height : 1;
      if (event.ctrlKey) {
        // A smooth zoom around the pointer: the delta moves the target, the drawn zoom eases
        // after it, and once the wheel rests the zoom settles on the nearest level.
        stopMoves();
        const change = wheelZoomLevels(event.deltaY * lines);
        const aimed = zoomMotion.current?.target ?? here.level;
        const target = clampLevel(aimed + change);
        if (change === 0 || (target === aimed && zoomMotion.current === null)) return;
        const box = node.getBoundingClientRect();
        const along =
          (horizontal ? box.right - event.clientX : event.clientY - box.top) - here.inset;
        const moving = aimZoom(target, timeAt(along, here.view, here.height), along, here.live);
        if (moving.idle !== null) clearTimeout(moving.idle);
        const idle = setTimeout(() => {
          if (zoomMotion.current === moving) settleZoom(moving);
        }, WHEEL_SETTLE_MS);
        moving.set({ idle });
        runZoom(moving);
        movedByHand(here.now);
        return;
      }
      // The glide of the wheel before goes on from where it is drawn, toward the new target.
      stopFlick();
      stopEdge();
      finishZoom();
      // A horizontal scale answers a sideways wheel too: to the right is later.
      const delta =
        horizontal && Math.abs(event.deltaX) > Math.abs(event.deltaY)
          ? -event.deltaX
          : event.deltaY;
      const pixels = delta * lines;
      const span = spanOf(here.view);
      const gliding = glide.current;
      // Down the scale is into the past, as on a page. Only live may follow now again.
      const target = clampWindow(
        (gliding?.target ?? here.view.topMs) - (pixels / here.height) * span,
        span,
        here.bounds,
      );
      glideTo(target, gliding?.followsNow ?? here.live);
      movedByHand(here.now);
    };
    const pictures = strip.current;
    node.addEventListener('wheel', onWheel, { passive: false });
    pictures?.addEventListener('wheel', onWheel, { passive: false });
    return () => {
      node.removeEventListener('wheel', onWheel);
      pictures?.removeEventListener('wheel', onWheel);
    };
    // The handler reads the rest from `latest` and `callbacks`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [horizontal, marksOn, stripOpen]);

  // The rest of the scroller (its head, the zoom and jump buttons) consumes the wheel too, so the
  // page or grid behind it never scrolls under a pointer that is over the scroller.
  useEffect(() => {
    const node = root.current;
    if (!node) return;
    const onWheel = (event: WheelEvent) => {
      if (!scale.current?.contains(event.target as Node)) event.preventDefault();
    };
    node.addEventListener('wheel', onWheel, { passive: false });
    return () => {
      node.removeEventListener('wheel', onWheel);
    };
  }, []);

  /** What the track says at a moment, in words; null while it is not known (no coverage, or loading there). */
  const wordsAt = (timeMs: number): string | null => {
    if (loadingAt(unloaded, timeMs)) return 'Loading…';
    if (loaded === null) return null;
    const reach = (TICK_REACH_PX / height) * span;
    return describeTrackAt(qualities, loaded.value.drops, timeMs, now, reach);
  };

  const playheadY = positionOf(at, view, height);
  const onScale = playheadY >= 0 && playheadY <= height;
  // On a phone the playhead's pill is wider than the narrow scale and lies across the label column
  // a label it covers is hidden (its tick stays) and comes back once it moves on.
  const pillCovers = (labelY: number) =>
    phone &&
    !horizontal &&
    onScale &&
    !rangeOn &&
    Math.abs(labelY - playheadY) < PILL_LABEL_CLEAR_PX;
  /** The edge the playhead lies beyond when it is scrolled out of view. */
  const away = playheadSide(playheadY, height, horizontal);
  /** The off-screen playhead's pill: the view glides back to it, as the wheel glides. */
  const goToPlayhead = () => {
    stopMotion();
    glideTo(clampTop(showMoment(view, at, now).topMs, now), live);
    scale.current?.focus();
  };
  // The moment is in a gap of the footage: a chip on the scale says where the nearest is. While a
  // range is selected the span's hatching says it.
  const gap =
    playing && drag === null && !rangeOn && neighbours !== null && neighbours.inGap
      ? gapChipWords(clock, neighbours)
      : null;
  // Where Bullseye or the camera was offline, drawn where the coverage is known. On a standing
  // scale the words keep out of the playhead's pill, and out of the gap's chip where they share its
  // column (no pictures beside the scale, off a phone).
  const bandLayout = known === null ? [] : layoutBands(offline, footageSpans, known, view, height);
  const bandSide = stripOpen ? 'pictures' : 'scale';
  const labelYs = labels.map((label) => label.y);
  // The strip's pictures, read here too so that a band's words never lie over one.
  const stripPictures = useStripPictures(shownEvents, view, height, inset, horizontal, thumbPx);
  const pictureSpans = useMemo(() => {
    if (!stripOpen || horizontal) return [];
    const half = thumbAlongPx(thumbPx, horizontal) / 2;
    return stripPictures.map((one) => ({ from: one.along - half, to: one.along + half }));
  }, [stripOpen, horizontal, thumbPx, stripPictures]);
  const bandChip =
    onScale && !horizontal && !rangeOn
      ? {
          atPx: playheadY,
          flip: playheadY + inset > (height + 2 * inset) / 2,
          chip: gap !== null && !phone && bandSide === 'scale',
        }
      : null;
  // The hover pill: the time alone (what the track holds there is its thickness and shade). It
  // keeps clear of the playhead's pill by going to the other side of its line.
  const shown = hover !== null && (drag === null || held);
  // The time under the pointer now: the view may have moved (the wheel, a tick of now) since it did.
  const hoverMs = hover === null ? null : timeAt(hover.y, view, height);
  const pillAlong = horizontal ? HOVER_PILL_ALONG_PX : 20;
  const side =
    hover === null
      ? 'before'
      : pillSide(
          hover.y,
          onScale && drag === null ? playheadY : null,
          pillAlong,
          horizontal ? 84 : 20,
          { from: -inset, to: height + inset },
        );
  const hovered = hoverMs === null || !shown ? null : barAt(bars, hoverMs);
  const settled = live || (loaded !== null && !loadingAt(unloaded, at)) ? wordsAt(at) : null;
  const quality = settled === null ? '' : `, ${settled.charAt(0).toLowerCase()}${settled.slice(1)}`;
  const valueText = live
    ? `Live, ${clock.clock(now)}`
    : playing
      ? `Playback, ${clock.full(at)}${quality}`
      : heldAt !== null && dragAt === null
        ? `Paused at ${clock.full(at)}${quality}`
        : `${clock.full(at)}${quality}`;

  /** The pointer handling of the scale: on the scale itself, or, with marks, on the host that holds both. */
  const pointerHandlers = {
    onPointerDown: (event: PointerEvent<HTMLDivElement>) => {
      if (event.pointerType === 'mouse' && event.button !== 0) return;
      stopMotion();
      // A press on a mark is a tap until it moves: the mark opens on its click. It takes the pointer
      // for the scale only when it becomes a pan or a pinch, and then its click is not a tap.
      // A press on a picture of the strip is the same: its click plays it, a drag pans the scale.
      const fromMark =
        marksOn &&
        event.target instanceof Element &&
        event.target.closest('[data-event-mark], [data-event-thumb]') !== null;
      const fromStrip = event.currentTarget === strip.current;
      if (pointers.current.size === 0) {
        suppressClick.current = false;
        onMark.current = fromMark ? event.pointerId : null;
      }
      if (!fromMark) capture(event.currentTarget, event.pointerId);
      scale.current?.focus();
      pointers.current.set(event.pointerId, { x: event.clientX, y: event.clientY });
      setHover(null);
      endRest();
      const along = alongOf(event);
      if (pointers.current.size > 1) {
        // A second finger: the zoom. What the first one was doing is dropped, without a seek.
        if (gesture.current?.kind === 'pinch') return;
        cancelGesture();
        const [first, second] = [...pointers.current.entries()];
        if (!first || !second || pointers.current.size > 2) return;
        const middle = middleOf(first[1], second[1], event.currentTarget);
        capture(event.currentTarget, first[0]);
        if (onMark.current !== null || fromMark) suppressClick.current = true;
        // The fingers take the zoom from where it is drawn, between two levels or not.
        holdZoom();
        gesture.current = {
          kind: 'pinch',
          ids: [first[0], second[0]],
          startDistance: apart(first[1], second[1]),
          startZoom: latest.current.level,
          anchorMs: timeAt(middle, latest.current.view, height),
          middle,
        };
        return;
      }
      const type = event.pointerType;
      // In live the handle is at now, where the newest marks are: a mark there opens, it is not the handle.
      if (onScale && !fromStrip && !(fromMark && live) && takesHandle(along, playheadY, type)) {
        // The handle wins over a mark under it: it follows the finger, from where it is.
        if (fromMark) {
          capture(event.currentTarget, event.pointerId);
          onMark.current = null;
          suppressClick.current = true;
        }
        gesture.current = {
          kind: 'handle',
          id: event.pointerId,
          type,
          x: event.clientX,
          y: event.clientY,
          offset: playheadY - along,
          startAlong: along,
          along,
          rawAlong: along + inset,
          moved: false,
          top: null,
          followsNow: top === null && !playing,
        };
        return;
      }
      gesture.current = {
        kind: 'pending',
        id: event.pointerId,
        type,
        x: event.clientX,
        y: event.clientY,
        startAlong: along,
        startedAt: frameClock(),
      };
      if (type === 'touch') {
        // A press held on the spot shows the pill, as the mouse over the track does.
        startRest(along, () => {
          setHover({ y: rest.current.along });
          setHeld(true);
        });
      }
    },
    onPointerMove: (event: PointerEvent<HTMLDivElement>) => {
      const known = pointers.current.get(event.pointerId);
      if (known) pointers.current.set(event.pointerId, { x: event.clientX, y: event.clientY });
      const g = gesture.current;
      const along = alongOf(event);
      if (g?.kind === 'pinch') {
        const [first, second] = g.ids.map((id) => pointers.current.get(id));
        if (!first || !second || !g.ids.includes(event.pointerId)) return;
        // The scale follows the fingers' distance continuously (between levels too), around the
        // moment under their middle; it settles on a level when they lift, as the wheel's does.
        const here = latest.current;
        const at = pinchZoom(g.startZoom, g.startDistance, apart(first, second));
        const middle = middleOf(first, second, event.currentTarget);
        g.middle = middle;
        const next = zoomAround(at, g.anchorMs, middle, here.height, here.bounds);
        setShownZoom(next.zoom);
        settleTop(next.topMs, here.live);
        movedByHand(here.now);
        return;
      }
      if (g?.kind === 'handle' && g.id === event.pointerId) {
        g.along = along;
        g.rawAlong = along + inset;
        if (!g.moved) {
          if (isTap(pressDistance(g, event), g.type)) return;
          g.moved = true;
        }
        followHandle(g, g.top === null ? view : { topMs: g.top, zoom: level });
        if (edgeScroll(g.rawAlong, height + 2 * inset) !== 0) scrollAtEdge();
        return;
      }
      if (g?.kind === 'pan' && g.id === event.pointerId) {
        const next = panTop(g.startTop, g.startAlong, along, view, height, bounds);
        g.lastTop = next;
        g.velocity.add(frameClock(), along);
        settleTop(next, live);
        movedByHand(now);
        return;
      }
      if (g?.kind === 'pending' && g.id === event.pointerId) {
        if (held) {
          // A press held to look: the pill follows the finger, and nothing else moves.
          setHover({ y: along });
          return;
        }
        if (isTap(pressDistance(g, event), g.type)) return;
        // Moving is a drag, not a hold: the track follows the finger, 1:1.
        endRest();
        // Begun on a mark, it is the scale's now: the mark does not open at its end.
        if (onMark.current === g.id) {
          capture(event.currentTarget, g.id);
          suppressClick.current = true;
        }
        const velocity = new VelocityTracker();
        velocity.add(g.startedAt, g.startAlong);
        velocity.add(frameClock(), along);
        const startTop = view.topMs;
        const next = panTop(startTop, g.startAlong, along, view, height, bounds);
        gesture.current = {
          kind: 'pan',
          id: g.id,
          type: g.type,
          startAlong: g.startAlong,
          startTop,
          lastTop: next,
          velocity,
        };
        setPanning(true);
        settleTop(next, live);
        movedByHand(now);
        return;
      }
      if (g !== null || event.pointerType === 'touch') return;
      // The pictures say their own time: the scale's pill is for the scale.
      if (event.currentTarget === strip.current) return;
      setHover({ y: along });
    },
    onPointerUp: (event: PointerEvent<HTMLDivElement>) => {
      pointers.current.delete(event.pointerId);
      if (pointers.current.size === 0) releaseClick();
      const g = gesture.current;
      if (g === null) return;
      if (g.kind === 'pinch') {
        if (!g.ids.includes(event.pointerId)) return;
        gesture.current = null;
        settlePinch(g);
        return;
      }
      if (g.id !== event.pointerId) return;
      gesture.current = null;
      stopEdge();
      endRest();
      if (g.kind === 'handle') {
        const target = dragging.current;
        dragging.current = null;
        setDrag(null);
        // A handle that did not move was a tap: the time under the finger is picked.
        if (!g.moved) {
          const tapped = targetOf(g.startAlong);
          if (tapped === 'live') goLive();
          else pick(tapped);
          return;
        }
        if (target === null) return;
        if (target === 'live') goLive();
        else pick(target);
        return;
      }
      if (g.kind === 'pan') {
        const speed = g.velocity.velocity(frameClock());
        // A mouse stops where it is let go; a finger carries the window on.
        if (g.type !== 'mouse' && flickMoves(speed)) {
          flick(g.lastTop, speed, live);
        } else {
          setPanning(false);
        }
        return;
      }
      if (held) {
        // A press held to look is for looking: letting go does not seek.
        setHeld(false);
        setHover(null);
        return;
      }
      // A tap on a mark opens the mark (its click); it picks no time.
      if (onMark.current === g.id) {
        onMark.current = null;
        return;
      }
      // A tap on the track picks the time there.
      const target = targetOf(g.startAlong);
      if (target === 'live') goLive();
      else pick(target);
    },
    onPointerCancel: (event: PointerEvent<HTMLDivElement>) => {
      pointers.current.delete(event.pointerId);
      // A cancelled press has no click after it.
      suppressClick.current = false;
      cancelGesture();
    },
    onLostPointerCapture: (event: PointerEvent<HTMLDivElement>) => {
      // A touch is captured by what it pressed (a mark); handing it to the scale loses it there, and
      // that is not the end of the gesture: only the loss of the scale's own hold is.
      if (event.target !== event.currentTarget) return;
      pointers.current.delete(event.pointerId);
      // After a release the gesture is gone already; this is a capture lost under a drag.
      if (gesture.current !== null) cancelGesture();
    },
    onPointerLeave: () => {
      endRest();
      if (!held) setHover(null);
    },
  };

  const datePicker = choosing && (
    <DatePickerPopover
      anchor={dayButton}
      value={live ? null : clock.dateValue(at)}
      today={clock.dateValue(now)}
      hasFootage={
        extent === null
          ? undefined
          : (value) => {
              const day = clock.dayOfDateValue(value);
              return day === null || (day.toMs > extent.oldestMs && day.fromMs <= extent.newestMs);
            }
      }
      onClose={() => {
        setChoosing(false);
      }}
      onPick={(value) => {
        setChoosing(false);
        const day = clock.dayOfDateValue(value);
        if (!day) return;
        pick(Math.min(day.fromMs, now - 1000));
        setListDay((last) => ({ ...day, seq: (last?.seq ?? 0) + 1 }));
      }}
      onClear={
        live
          ? undefined
          : () => {
              setChoosing(false);
              goLive();
            }
      }
    />
  );
  const zoomGroup = (
    <div className={styles.scrollerZoom} role="group" aria-label="Zoom">
      <button
        type="button"
        className={styles.scrollerZoomButton}
        aria-label="Zoom out"
        title="Zoom out (Ctrl + scroll)"
        disabled={level >= ZOOM_SPANS_MS.length - 1}
        onClick={() => {
          zoomTo(1);
        }}
      >
        <Icon icon={ZoomOut} size="sm" />
      </button>
      <ZoomSlider level={level} onLevel={zoomToLevel} onStep={zoomTo} />
      <button
        type="button"
        className={styles.scrollerZoomButton}
        aria-label="Zoom in"
        title="Zoom in (Ctrl + scroll)"
        disabled={level <= 0}
        onClick={() => {
          zoomTo(-1);
        }}
      >
        <Icon icon={ZoomIn} size="sm" />
      </button>
    </div>
  );
  // The filter is the list's too: with the tabs it is there whatever the marks show (the grid's
  // timeline with its events off). It lists every kind this app knows, and the marks' and the
  // list's others.
  const filterMenu = (marksOn || tabsOn) && (
    <EventMarksMenu
      hidden={markFilter.hidden}
      onToggle={markFilter.toggle}
      events={menuEvents}
      scale={scale}
    />
  );
  // A phone held upright: the event filter is in the bar's "⋯" (its slot), the
  // zoom behind one small button at the top right, the calendar a button under it (2026-10-30).
  const menuSlot = useContext(StageMenuSlotContext);
  const [zoomOpen, setZoomOpen] = useState(false);
  const zoomRoot = useRef<HTMLDivElement>(null);
  const zoomToggle = useRef<HTMLButtonElement>(null);
  useDismiss(phone && zoomOpen, zoomRoot, (byKeyboard) => {
    setZoomOpen(false);
    if (byKeyboard) zoomToggle.current?.focus();
  });
  const phoneHead = phone && (
    <>
      <div className={styles.scrollerPhoneTop}>
        {/* Now is at the top of the scale, and the time runs down from it. */}
        <span
          className={styles.scrollerLive}
          data-pressed={live ? '' : undefined}
          aria-hidden="true"
        >
          LIVE
        </span>
        {/* The zoom, and under it the calendar: in this order on screen and on Tab. */}
        <div className={styles.scrollerPhoneStack}>
          <div className={styles.scrollerPhoneTools}>
            {/*
             * The grid's scale has no bar of its own with a "⋯": its filter stands beside the zoom,
             * outside the zoom's own box, so that a tap on it shuts the zoom's panel.
             */}
            {menuSlot === null && filterMenu}
            <div ref={zoomRoot} className={styles.scrollerPhoneZoom}>
              <button
                ref={zoomToggle}
                type="button"
                className={styles.scrollerZoomButton}
                aria-label="Zoom"
                title="Zoom (or pinch the scale)"
                aria-expanded={zoomOpen}
                onClick={() => {
                  setZoomOpen((was) => !was);
                }}
              >
                <Icon icon={ZoomIn} size="sm" />
              </button>
              {zoomOpen && <div className={styles.scrollerPhoneZoomPanel}>{zoomGroup}</div>}
            </div>
          </div>
          {/*
           * The calendar is a button under the zoom, as small as it: the date is read out, not shown, as the scale's
           * labels and pill show the time.
           */}
          <button
            ref={dayButton}
            type="button"
            className={styles.scrollerZoomButton}
            aria-label={`${formatDateWords(at, { timeZone: clock.timeZone })}. Choose a day`}
            title="Choose a day"
            aria-haspopup="dialog"
            aria-expanded={choosing}
            onClick={() => {
              setChoosing(true);
            }}
          >
            <Icon icon={CalendarDays} size="sm" />
          </button>
          {datePicker}
        </div>
      </div>
      {filterMenu && menuSlot?.node && createPortal(filterMenu, menuSlot.node)}
    </>
  );
  const phoneFoot = phone && (
    <div className={styles.scrollerPhoneFoot}>
      {!live && (
        <button
          type="button"
          className={styles.scrollerGoLive}
          aria-label="Back to live"
          title="Back to live (L)"
          onClick={goLive}
        >
          Live
        </button>
      )}
    </div>
  );

  return (
    <section
      ref={root}
      className={styles.scroller}
      aria-label="Time"
      data-horizontal={horizontal ? '' : undefined}
      data-strip={stripOpen ? '' : undefined}
      data-phone={phone ? '' : undefined}
      // One camera's head (the thin zoom, room above the date) is its own; the grid keeps its zoom.
      data-tabs={tabsOn && !gridTabs ? '' : undefined}
      data-grid-tabs={gridTabs ? '' : undefined}
      style={{ '--strip-thumb-width': `${String(thumbPx)}px` } as CSSProperties}
      onPointerDownCapture={touch}
      onKeyDownCapture={touch}
      onWheelCapture={touch}
      onFocusCapture={touch}
    >
      {phoneHead}
      {!phone && (
        <>
          <div className={styles.scrollerHead}>
            {/* The day shown is the button that opens the calendar. */}
            <button
              ref={dayButton}
              type="button"
              className={styles.scrollerDay}
              aria-label={`${formatDateWords(at, { timeZone: clock.timeZone })}. Choose a day`}
              title="Choose a day"
              aria-haspopup="dialog"
              aria-expanded={choosing}
              onClick={() => {
                setChoosing(true);
              }}
            >
              <span className={styles.scrollerDate}>
                {formatDateWords(at, { timeZone: clock.timeZone })}
              </span>
              <Icon icon={ChevronDown} size="sm" />
            </button>
            {datePicker}
          </div>
          {zoomGroup}
          {tabsOn && (
            <Tabs
              label="Time panel"
              tabs={[
                { value: 'timeline', label: 'Timeline' },
                { value: 'detections', label: 'Detections' },
              ]}
              value={tab}
              onChange={setTab}
              idBase={tabsId}
              className={styles.scrollerTabs}
            />
          )}
        </>
      )}
      <div
        className={tabsOn ? styles.scrollerTimeline : styles.scrollerContents}
        role={tabsOn ? 'tabpanel' : undefined}
        id={tabsOn ? panelId(tabsId, 'timeline') : undefined}
        aria-labelledby={tabsOn ? tabId(tabsId, 'timeline') : undefined}
        hidden={listing}
      >
        {!phone && (
          <div className={styles.scrollerJumps} data-marks={marksOn ? '' : undefined}>
            {/*
             * The LIVE pill, in the same place in both modes: pressed while live, and in Playback
             * the way back to live (L does the same).
             */}
            <button
              type="button"
              className={styles.scrollerLive}
              aria-pressed={live}
              aria-label={playing ? 'Back to live' : undefined}
              title={playing ? 'Back to live (L)' : undefined}
              data-away={playing ? '' : undefined}
              onClick={goLive}
            >
              LIVE
            </button>
            {filterMenu}
            {/* A standing scale always has its pictures: the toggle is for a scale on its side only. */}
            {marksOn && !picturesAlways && (
              <button
                type="button"
                className={pictureStyles.pictureToggle}
                aria-expanded={stripOpen}
                aria-label={stripOpen ? 'Hide event pictures' : 'Show event pictures'}
                title={stripOpen ? 'Hide event pictures' : 'Show event pictures'}
                onClick={() => {
                  writeStripOpen(!stripChosen);
                  setStripChosen(!stripChosen);
                }}
              >
                {/* Where the pictures open to (under a scale on its side), and back. */}
                <Icon icon={stripOpen ? ChevronUp : ChevronDown} size="sm" />
              </button>
            )}
          </div>
        )}
        <div className={styles.scrollerTrackRow} data-strip={stripOpen ? '' : undefined}>
          {/* The bands' gray, first in the row: the scale, its marks and the pictures lie over it. */}
          <div className={offlineStyles.offlineBandLayer} aria-hidden="true">
            <OfflineBandFills layout={bandLayout} inset={inset} horizontal={horizontal} />
          </div>
          <ScaleHost
            on={marksOn}
            hostRef={host}
            handlers={pointerHandlers}
            suppressClickRef={suppressClick}
            layer={
              <EventMarks
                events={shownEvents}
                waiting={skeletonBars(marksWaiting, view, height)}
                view={view}
                height={height}
                inset={inset}
                horizontal={horizontal}
                now={now}
                clock={clock}
                cameraName={naming}
                // Only a move by hand (`movedByHand`) or a new zoom closes the events window; the
                // scale following now or the picture by itself never does.
                closeKey={`${String(zoom)}|${String(handMoves)}`}
                onPlay={playEvent}
                leadInMs={leadInMs}
                scale={scale}
              />
            }
            over={
              <>
                {widestLabel !== null && (
                  <span className={styles.scrollerLabelSizer} aria-hidden="true">
                    {widestLabel}
                  </span>
                )}
                {gap !== null && onScale && (
                  <GapChip
                    words={gap.words}
                    name={gap.name}
                    title={`${gap.name} (${clock.full(gap.to)})`}
                    along={playheadY + inset}
                    length={height + 2 * inset}
                    horizontal={horizontal}
                    marks={marksOn}
                    onClick={() => {
                      (onJump ?? onPlayAt)?.(gap.to);
                    }}
                  />
                )}
                {away !== null && drag === null && !rangeOn && (
                  <PlayheadPill side={away} time={clock.clock(at)} onGo={goToPlayhead} />
                )}
                {range !== null && (
                  <RangeLayer
                    range={range.value}
                    onChange={range.onChange}
                    view={view}
                    height={height}
                    inset={inset}
                    horizontal={horizontal}
                    bounds={bounds}
                    clock={clock}
                    footage={footageSpans}
                    known={known}
                    marks={marksOn}
                    onScroll={(next) => {
                      stopMotion();
                      setTop(next);
                      movedByHand(now);
                    }}
                    onPreview={onPreview}
                    onPreviewCancel={onPreviewCancel}
                    onPick={pick}
                  />
                )}
              </>
            }
          >
            {/* The bands' words: over the marks and the pictures, under the playhead (z-index 2, later). */}
            <OfflineBandLabels
              layout={bandLayout}
              height={height}
              inset={inset}
              horizontal={horizontal}
              side={bandSide}
              chip={bandChip}
              timeLabels={labelYs}
              pictures={pictureSpans}
              timeWords={(ms) => clock.minute(ms)}
            />
            <div
              ref={scale}
              className={styles.scrollerScale}
              role="slider"
              tabIndex={0}
              aria-label="Time on the scale"
              aria-orientation={horizontal ? 'horizontal' : 'vertical'}
              aria-valuemin={Math.round(view.topMs - span)}
              aria-valuemax={Math.round(now)}
              aria-valuenow={Math.round(at)}
              aria-valuetext={valueText}
              data-live={live ? '' : undefined}
              data-playback={playing ? '' : undefined}
              // The window as it is drawn (its top, and how much time it shows), for a test to read.
              data-top={Math.round(view.topMs)}
              data-span={span}
              onKeyDown={onKeyDown}
              {...(marksOn ? {} : pointerHandlers)}
              data-panning={panning ? '' : undefined}
            >
              {minors.map((tick) => (
                <span
                  key={tick.timeMs}
                  className={styles.scrollerTick}
                  data-testid="minor-tick"
                  style={place(tick.y)}
                  aria-hidden="true"
                />
              ))}
              {labels.map((label) => (
                <span
                  key={label.timeMs}
                  className={styles.scrollerLabel}
                  data-day={label.day ? '' : undefined}
                  data-under={pillCovers(label.y) ? '' : undefined}
                  style={place(label.y)}
                  aria-hidden="true"
                >
                  {label.text}
                </span>
              ))}
              {skeleton.map((bone, index) => (
                <span
                  key={`skeleton-${String(index)}`}
                  className={styles.scrollerSkeleton}
                  data-testid="skeleton"
                  aria-hidden="true"
                  style={{
                    ...place(bone.top),
                    ...(horizontal ? { width: bone.height } : { height: bone.height }),
                  }}
                />
              ))}
              {bars.map((bar, index) => (
                <span
                  // The bars of a shade never overlap, and a bar is a place: its order is its key.
                  key={index}
                  className={styles.scrollerTrackBar}
                  data-testid="track"
                  data-shade={bar.shade}
                  data-hover={hovered === bar ? '' : undefined}
                  style={{
                    ...place(bar.top),
                    ...(horizontal ? { width: bar.height } : { height: bar.height }),
                  }}
                />
              ))}
              {ticks.map((tick) => (
                <span
                  key={tick.fromMs}
                  className={styles.scrollerLost}
                  data-testid="lost"
                  data-reason={tick.title}
                  style={place(tick.top)}
                />
              ))}
              {/* Phase 2: the dots of events, and thumbnails at close zoom, go in this lane. */}
              <span
                className={styles.scrollerEvents}
                data-testid="events-lane"
                data-events={events?.length ?? 0}
                aria-hidden="true"
              />
              {hover !== null && hoverMs !== null && shown && side !== 'hidden' && (
                <span
                  className={styles.scrollerHover}
                  data-testid="hover-line"
                  style={place(hover.y)}
                >
                  <span
                    className={styles.scrollerHoverPill}
                    data-testid="hover-pill"
                    data-side={side}
                  >
                    <span className={styles.scrollerHoverTime}>{clock.clock(hoverMs)}</span>
                  </span>
                </span>
              )}
              {panning && (
                <span
                  className={styles.scrollerPanTip}
                  data-testid="pan-tip"
                  style={place(height / 2)}
                  aria-hidden="true"
                >
                  {clock.clock(timeAt(height / 2, view, height))}
                </span>
              )}
              {onScale && (
                <span
                  className={styles.scrollerPlayhead}
                  data-testid="playhead"
                  style={place(playheadY)}
                  aria-hidden="true"
                >
                  {/* While a range is selected its grips have the times: the playhead is its line. */}
                  {!rangeOn && (
                    <span className={styles.scrollerPlayheadPill}>{clock.clock(at)}</span>
                  )}
                </span>
              )}
            </div>
          </ScaleHost>
          {/* After the scale, so the pictures come after it on Tab as they do on screen. */}
          {stripOpen && (
            <EventStrip
              placed={stripPictures}
              height={height}
              inset={inset}
              horizontal={horizontal}
              cameraName={naming}
              clock={clock}
              leadInMs={leadInMs}
              onPlay={playEvent}
              stripRef={strip}
              thumbPx={thumbPx}
              gestures={pointerHandlers}
              onClickCapture={(event) => {
                // A drag that began on a picture is a pan: the click that ends it plays nothing.
                if (!suppressClick.current || event.detail === 0 || !fromPage(event)) return;
                suppressClick.current = false;
                event.stopPropagation();
                event.preventDefault();
              }}
            />
          )}
        </div>
      </div>
      {listing && (
        <TabPanel idBase={tabsId} value="detections" className={styles.scrollerDetections}>
          <DetectionList
            events={dayList}
            cameraName={listNaming}
            clock={clock}
            leadInMs={leadInMs}
            onPlay={playListed}
            loading={dayEvents.loading}
            done={dayEvents.done}
            failed={dayEvents.failed}
            onMore={dayEvents.more}
            oldestMs={dayEvents.oldestMs}
            now={now}
            day={listDay}
          />
        </TabPanel>
      )}
      {phoneFoot}
      {marksOn && marksFailed && (
        <p className={styles.scrollerNote} role="status" data-testid="marks-note">
          Event marks could not be loaded.
        </p>
      )}
      {marksOn && marksTooMany && (
        <p className={styles.scrollerNote} role="status" data-testid="marks-note">
          Too many events to mark; narrow the time.
        </p>
      )}
      {failed && (
        <p className={styles.scrollerNote} role="status" data-testid="coverage-note">
          The footage could not be loaded. Trying again.
        </p>
      )}
      {indexingNote !== null && (
        <p className={styles.scrollerNote} role="status" data-testid="indexing-note">
          {indexingNote}
        </p>
      )}
      {loaded !== null && <p className="sr-only">Recorded footage is drawn on the scale.</p>}
    </section>
  );
}
