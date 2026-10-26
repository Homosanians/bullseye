import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import type { Span } from '../../video/playbackSchedule';
import { clampWindow, edgeScroll, isTap, scrolledTop, type Bounds } from '../scrollerGestures';
import { positionOf, spanOf, timeAt, type ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import { formatLength } from '../cases/caseText';
import {
  NUDGE_LARGE_MS,
  NUDGE_MS,
  gapsIn,
  moveEdge,
  edgeBounds,
  moveSpan,
  nudgeEdge,
  type ClipRange,
  type RangeEdge,
  type RangeMove,
} from './rangeSelect';
import styles from './rangeLayer.module.css';

/** The handles' targets: 44 px along the scale, outside the span, so that two never overlap. */
export const RANGE_HANDLE_PX = 44;
/** The room a grip's time needs outside the span: its pill's height, or on its side its width. */
const GRIP_PX = 24;
const GRIP_ALONG_PX = 88;
/** The span's length is written in it when the span is at least this long on the scale. */
const LENGTH_PX = 28;
const LENGTH_ALONG_PX = 84;

/** A drag on the layer: a handle, or the span's body (the whole span moves). */
interface RangeDrag {
  kind: RangeEdge | 'body';
  id: number;
  type: string;
  x: number;
  y: number;
  /** From the finger to the handle's line, along the scale, when it was taken. */
  offset: number;
  /** The moment under the finger when the body was taken. */
  grabMs: number;
  startRange: ClipRange;
  along: number;
  moved: boolean;
  /** The top while the window scrolls by itself at an end. */
  top: number | null;
}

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

const frameClock = (): number => performance.now();
/** Now on the wall clock: what a range may not pass (read when a handle moves, never when drawing). */
const wallClock = (): number => Date.now();

/** What an element of the layer drags, from its `data-drag`. */
function dragKind(element: HTMLElement): RangeDrag['kind'] {
  const kind = element.dataset.drag;
  return kind === 'start' || kind === 'end' ? kind : 'body';
}

export interface RangeLayerProps {
  range: ClipRange;
  onChange: (move: RangeMove) => void;
  view: ScaleView;
  /** The scale's length along, without its insets. */
  height: number;
  inset: number;
  horizontal: boolean;
  bounds: Bounds;
  clock: ZoneClock;
  /** Where there is footage (either quality), and the window the coverage was asked for. */
  footage: readonly Span[];
  known: { fromMs: number; toMs: number } | null;
  /** The scale has event marks: they keep their column (above the span's body). */
  marks: boolean;
  /** The window moves (a handle held at an end of the scale). */
  onScroll: (topMs: number) => void;
  /** While a handle is dragged: the picture previews its moment. */
  onPreview?: (timeMs: number) => void;
  onPreviewCancel?: () => void;
  /** A tap on the span's body: the playhead goes there, as a tap on the scale does. */
  onPick: (timeMs: number) => void;
}

/**
 * The clip range on the time scale: the span between two handles, its times at the handles, and
 * the parts with no footage hatched. A handle is dragged (pointer or touch, 44 px targets) or
 * nudged with the arrow keys; the span's body, over the track, moves the whole span. Held at an
 * end of the scale, a handle scrolls the window, as the playhead does. The layer is the scale's
 * sibling, so that its handles can be reached, and a press on it is never the scale's gesture.
 */
export function RangeLayer({
  range,
  onChange,
  view,
  height,
  inset,
  horizontal,
  bounds,
  clock,
  footage,
  known,
  marks,
  onScroll,
  onPreview,
  onPreviewCancel,
  onPick,
}: RangeLayerProps) {
  const root = useRef<HTMLDivElement>(null);
  const drag = useRef<RangeDrag | null>(null);
  const [dragging, setDragging] = useState<RangeDrag['kind'] | null>(null);
  const stopEdge = useRef<(() => void) | null>(null);
  const latest = useRef({ range, view, height, inset, bounds, onChange, onScroll, onPreview });
  useEffect(() => {
    latest.current = { range, view, height, inset, bounds, onChange, onScroll, onPreview };
  });
  useEffect(
    () => () => {
      stopEdge.current?.();
    },
    [],
  );

  const gaps = useMemo(() => gapsIn(range, footage, known), [range, footage, known]);

  /** Pixels from the now end of the layer, insets included, to a moment. */
  const at = (timeMs: number) => positionOf(timeMs, view, height) + inset;
  const length = height + 2 * inset;
  const clampPx = (px: number) => Math.max(0, Math.min(length, px));
  /** A stretch from `later` to `earlier` along the scale, as a box. */
  const stretch = (later: number, earlier: number) => {
    const from = clampPx(at(later));
    const to = clampPx(at(earlier));
    return horizontal ? { right: from, width: to - from } : { top: from, height: to - from };
  };
  const endPx = at(range.endMs);
  const startPx = at(range.startMs);
  // The length at the span itself, in its middle, where the span shown is long enough for it.
  const shownFrom = clampPx(endPx);
  const shownTo = clampPx(startPx);
  const middlePx = (shownFrom + shownTo) / 2;
  const lengthFits = shownTo - shownFrom >= (horizontal ? LENGTH_ALONG_PX : LENGTH_PX);

  /** How far along the scale, from its now end, a pointer is. */
  const alongOf = (event: { clientX: number; clientY: number }) => {
    const box = root.current?.getBoundingClientRect();
    if (!box) return 0;
    return (horizontal ? box.right - event.clientX : event.clientY - box.top) - inset;
  };

  /** Applies the drag with the pointer at `along` on the window `on`. */
  const apply = (d: RangeDrag, on: ScaleView) => {
    const here = latest.current;
    const now = { nowMs: wallClock() };
    let move: RangeMove;
    let previewMs: number;
    if (d.kind === 'body') {
      const delta = timeAt(d.along, on, here.height) - d.grabMs;
      move = moveSpan(d.startRange, delta, now);
      previewMs = move.range.startMs;
    } else {
      move = moveEdge(here.range, d.kind, timeAt(d.along + d.offset, on, here.height), now);
      previewMs = d.kind === 'start' ? move.range.startMs : move.range.endMs;
    }
    here.onChange(move);
    here.onPreview?.(previewMs);
  };

  /** Scrolls the window while the drag is held near an end of the scale. */
  const scrollAtEdge = () => {
    if (stopEdge.current !== null) return;
    let last = frameClock();
    const frame = () => {
      stopEdge.current = null;
      const d = drag.current;
      if (!d?.moved) return;
      const here = latest.current;
      const speed = edgeScroll(d.along + here.inset, here.height + 2 * here.inset);
      if (speed === 0) return;
      const now = frameClock();
      const elapsed = Math.min(now - last, 100);
      last = now;
      const from = d.top ?? here.view.topMs;
      const next = scrolledTop(from, speed, elapsed, here.view, here.height, here.bounds);
      if (next === from) return;
      d.top = next;
      here.onScroll(next);
      apply(d, { topMs: next, zoom: here.view.zoom });
      stopEdge.current = nextFrame(frame);
    };
    stopEdge.current = nextFrame(frame);
  };

  const end = (moved: boolean) => {
    drag.current = null;
    setDragging(null);
    stopEdge.current?.();
    stopEdge.current = null;
    if (moved) onPreviewCancel?.();
  };

  /** The pointer on a grip or the body; which one is the element's `data-drag`. */
  const handlers = {
    onPointerDown: (event: PointerEvent<HTMLDivElement>) => {
      event.stopPropagation();
      if (event.pointerType === 'mouse' && event.button !== 0) return;
      if (drag.current !== null) return;
      const kind = dragKind(event.currentTarget);
      try {
        event.currentTarget.setPointerCapture(event.pointerId);
      } catch {
        // Without capture the drag ends at the edge of the handle.
      }
      if (kind !== 'body') event.currentTarget.focus();
      const along = alongOf(event);
      const edgePx = positionOf(kind === 'start' ? range.startMs : range.endMs, view, height);
      drag.current = {
        kind,
        id: event.pointerId,
        type: event.pointerType,
        x: event.clientX,
        y: event.clientY,
        offset: kind === 'body' ? 0 : edgePx - along,
        grabMs: timeAt(along, view, height),
        startRange: range,
        along,
        moved: false,
        top: null,
      };
    },
    onPointerMove: (event: PointerEvent<HTMLDivElement>) => {
      event.stopPropagation();
      const d = drag.current;
      if (d?.id !== event.pointerId) return;
      d.along = alongOf(event);
      if (!d.moved) {
        const x = Number.isFinite(event.clientX) ? event.clientX - d.x : 0;
        const y = Number.isFinite(event.clientY) ? event.clientY - d.y : 0;
        if (isTap(Math.hypot(x, y), d.type)) return;
        d.moved = true;
        setDragging(d.kind);
      }
      apply(d, d.top === null ? view : { topMs: d.top, zoom: view.zoom });
      if (edgeScroll(d.along + inset, length) !== 0) scrollAtEdge();
    },
    onPointerUp: (event: PointerEvent<HTMLDivElement>) => {
      event.stopPropagation();
      const d = drag.current;
      if (d?.id !== event.pointerId) return;
      // A tap on the body puts the playhead there; a tap on a handle only takes the focus.
      if (!d.moved && d.kind === 'body') onPick(Math.round(timeAt(d.along, view, height)));
      end(d.moved);
    },
    onPointerCancel: (event: PointerEvent<HTMLDivElement>) => {
      event.stopPropagation();
      const d = drag.current;
      if (d?.id === event.pointerId) end(d.moved);
    },
    onLostPointerCapture: (event: PointerEvent<HTMLDivElement>) => {
      const d = drag.current;
      if (d?.id === event.pointerId) end(d.moved);
    },
  };

  const onKeyDown = (edge: RangeEdge) => (event: KeyboardEvent<HTMLDivElement>) => {
    const later = horizontal ? ['ArrowRight', 'ArrowUp'] : ['ArrowUp', 'ArrowRight'];
    const earlier = horizontal ? ['ArrowLeft', 'ArrowDown'] : ['ArrowDown', 'ArrowLeft'];
    const sign = later.includes(event.key) ? 1 : earlier.includes(event.key) ? -1 : 0;
    const now = { nowMs: wallClock() };
    let move: RangeMove;
    if (event.key === 'Home' || event.key === 'End') {
      // Home: as early as the handle goes; End: as late (six hours from the other end, or now).
      const reach = edgeBounds(range, edge, now);
      move = moveEdge(range, edge, event.key === 'Home' ? reach.minMs : reach.maxMs, now);
    } else if (sign !== 0) {
      move = nudgeEdge(range, edge, (event.shiftKey ? NUDGE_LARGE_MS : NUDGE_MS) * sign, now);
    } else {
      return;
    }
    event.preventDefault();
    event.stopPropagation();
    onChange(move);
    // A handle nudged out of the window brings the window along.
    const moved = edge === 'start' ? move.range.startMs : move.range.endMs;
    const span = spanOf(view);
    if (moved > view.topMs || moved < view.topMs - span) {
      onScroll(clampWindow(moved + span / 2, span, bounds));
    }
  };

  const handle = (edge: RangeEdge) => {
    const timeMs = edge === 'start' ? range.startMs : range.endMs;
    const px = edge === 'start' ? startPx : endPx;
    const visible = px >= -RANGE_HANDLE_PX && px <= length + RANGE_HANDLE_PX;
    // Too near the end of the scale for its grip outside the span: the grip goes inside.
    const room = edge === 'end' ? px : length - px;
    const inside = room < (horizontal ? GRIP_ALONG_PX : GRIP_PX);
    const reach = edgeBounds(range, edge, bounds);
    return (
      <div
        className={styles.anchor}
        data-edge={edge}
        style={horizontal ? { right: px } : { top: px }}
        hidden={!visible}
      >
        <div
          role="slider"
          tabIndex={0}
          className={styles.handle}
          data-testid={`clip-${edge}`}
          // The grip lies outside its zero-sized place on purpose: past the span, on the line.
          data-overlay=""
          data-edge={edge}
          data-inside={inside ? '' : undefined}
          data-dragging={dragging === edge ? '' : undefined}
          aria-label={edge === 'start' ? 'Start of the clip' : 'End of the clip'}
          aria-orientation={horizontal ? 'horizontal' : 'vertical'}
          aria-valuemin={reach.minMs}
          aria-valuemax={reach.maxMs}
          aria-valuenow={timeMs}
          aria-valuetext={clock.full(timeMs)}
          onKeyDown={onKeyDown(edge)}
          data-drag={edge}
          {...handlers}
        >
          <span className={styles.grip}>{clock.clock(timeMs)}</span>
        </div>
      </div>
    );
  };

  return (
    <div
      ref={root}
      className={styles.layer}
      data-horizontal={horizontal ? '' : undefined}
      data-marks={marks ? '' : undefined}
      data-testid="clip-range"
      data-overlay=""
    >
      <div
        className={styles.span}
        data-testid="clip-span"
        style={stretch(range.endMs, range.startMs)}
        aria-hidden="true"
      />
      {gaps.map((gap) => (
        <div
          key={gap.startMs}
          className={styles.gap}
          data-testid="clip-gap"
          style={stretch(gap.endMs, gap.startMs)}
          aria-hidden="true"
        />
      ))}
      {lengthFits && (
        <span
          className={styles.length}
          data-testid="clip-span-length"
          style={horizontal ? { right: middlePx } : { top: middlePx }}
          aria-hidden="true"
        >
          {formatLength(range.endMs - range.startMs)}
        </span>
      )}
      <div
        className={styles.body}
        data-testid="clip-body"
        data-dragging={dragging === 'body' ? '' : undefined}
        style={stretch(range.endMs, range.startMs)}
        aria-hidden="true"
        title="Drag to move the clip"
        data-drag="body"
        {...handlers}
      />
      {handle('end')}
      {handle('start')}
    </div>
  );
}
