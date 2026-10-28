import { useEffect, useRef, type KeyboardEvent, type PointerEvent } from 'react';
import { ZOOM_SPANS_MS } from '../timeScale';
import styles from '../screens.module.css';

/** The finest zoom's index is 0 and the coarsest the last; the slider runs coarse to fine. */
const LAST = ZOOM_SPANS_MS.length - 1;
/** How far a wheel (in pixels) turns before the zoom takes one step: a trackpad sends many small turns. */
export const ZOOM_WHEEL_STEP_PX = 40;
/** Page Up and Page Down move this many levels. */
const PAGE_LEVELS = 2;

/** The span a level shows, short: "5 min", "1 h", "24 h". */
export function zoomLevelWords(level: number): string {
  const span = ZOOM_SPANS_MS[Math.max(0, Math.min(LAST, Math.round(level)))] ?? 0;
  const minutes = span / 60_000;
  return minutes < 60 ? `${String(minutes)} min` : `${String(minutes / 60)} h`;
}

/** The slider's value of a zoom level: 0 for the coarsest, the highest for the finest. */
export const sliderValueOf = (level: number) => LAST - Math.round(level);

interface ZoomSliderProps {
  /** The zoom drawn now (it eases between levels): the thumb, the value and the label follow it. */
  level: number;
  /** A level was picked (the track, a drag, Home or End): the scroller eases there, around the playhead. */
  onLevel: (level: number) => void;
  /** Steps from where the zoom is going (the arrows, the Page keys, the wheel): + is coarser. */
  onStep: (levels: number) => void;
}

/**
 * The zoom between − and + as a real slider: coarse at the left, fine at the
 * right. Drag the thumb or press the track to set it; the wheel over it zooms (up is in, with no
 * Ctrl); the arrows step, Page Up and Page Down step two, Home is the coarsest and End the
 * finest. Every change is the buttons' eased zoom, anchored at the playhead.
 */
export function ZoomSlider({ level, onLevel, onStep }: ZoomSliderProps) {
  const track = useRef<HTMLSpanElement>(null);
  const node = useRef<HTMLSpanElement>(null);
  const dragging = useRef<number | null>(null);
  const latest = useRef({ level, onLevel, onStep });
  useEffect(() => {
    latest.current = { level, onLevel, onStep };
  });

  const pick = (next: number) => {
    latest.current.onLevel(Math.max(0, Math.min(LAST, Math.round(next))));
  };
  /** The level under the pointer, along the track. */
  const levelAt = (clientX: number) => {
    // The track, or the whole slider where the track has no width of its own.
    const trackBox = track.current?.getBoundingClientRect();
    const box = trackBox && trackBox.width > 0 ? trackBox : node.current?.getBoundingClientRect();
    if (!box || box.width <= 0) return latest.current.level;
    const share = Math.max(0, Math.min(1, (clientX - box.left) / box.width));
    return LAST - Math.round(share * LAST);
  };

  // The wheel over the slider zooms without Ctrl: a listener of its own, as React's is passive.
  useEffect(() => {
    const element = node.current;
    if (!element) return;
    let turned = 0;
    const onWheel = (event: WheelEvent) => {
      event.preventDefault();
      event.stopPropagation();
      const lines = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? 400 : 1;
      turned += event.deltaY * lines;
      if (Math.abs(turned) < ZOOM_WHEEL_STEP_PX) return;
      // Up (a negative delta) is finer: a lower level.
      const steps = Math.trunc(turned / ZOOM_WHEEL_STEP_PX);
      turned -= steps * ZOOM_WHEEL_STEP_PX;
      latest.current.onStep(steps);
    };
    element.addEventListener('wheel', onWheel, { passive: false });
    return () => {
      element.removeEventListener('wheel', onWheel);
    };
  }, []);

  const onKeyDown = (event: KeyboardEvent<HTMLSpanElement>) => {
    // Right and Up are finer (a lower level), as the value goes up.
    const steps: Record<string, number> = {
      ArrowRight: -1,
      ArrowUp: -1,
      ArrowLeft: 1,
      ArrowDown: 1,
      PageUp: -PAGE_LEVELS,
      PageDown: PAGE_LEVELS,
    };
    const ends: Record<string, number> = { Home: LAST, End: 0 };
    const step = steps[event.key];
    const end = ends[event.key];
    if (step === undefined && end === undefined) return;
    event.preventDefault();
    event.stopPropagation();
    if (step !== undefined) onStep(step);
    else if (end !== undefined) pick(end);
  };

  const onPointerDown = (event: PointerEvent<HTMLSpanElement>) => {
    if (event.pointerType === 'mouse' && event.button !== 0) return;
    event.preventDefault();
    event.stopPropagation();
    node.current?.focus();
    try {
      event.currentTarget.setPointerCapture(event.pointerId);
    } catch {
      // Without pointer capture the drag ends at the slider's edge.
    }
    dragging.current = event.pointerId;
    pick(levelAt(event.clientX));
  };
  const onPointerMove = (event: PointerEvent<HTMLSpanElement>) => {
    if (dragging.current !== event.pointerId) return;
    event.stopPropagation();
    pick(levelAt(event.clientX));
  };
  const onPointerEnd = (event: PointerEvent<HTMLSpanElement>) => {
    if (dragging.current !== event.pointerId) return;
    event.stopPropagation();
    dragging.current = null;
  };

  const share = (LAST - Math.max(0, Math.min(LAST, level))) / LAST;
  const percent = `${String(Math.round(share * 1000) / 10)}%`;
  const words = zoomLevelWords(level);
  return (
    <span
      ref={node}
      role="slider"
      tabIndex={0}
      className={styles.scrollerZoomSlider}
      aria-label="Zoom level"
      aria-orientation="horizontal"
      aria-valuemin={0}
      aria-valuemax={LAST}
      aria-valuenow={sliderValueOf(level)}
      aria-valuetext={`${words} on the scale`}
      title={`${words} on the scale (scroll to zoom)`}
      data-testid="zoom-slider"
      onKeyDown={onKeyDown}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerUp={onPointerEnd}
      onPointerCancel={onPointerEnd}
    >
      <span ref={track} className={styles.scrollerZoomTrack} aria-hidden="true">
        <span className={styles.scrollerZoomFill} style={{ width: percent }} />
        <span className={styles.scrollerZoomThumb} style={{ left: percent }} />
      </span>
      <span className={styles.scrollerZoomLabel} aria-hidden="true">
        {words}
      </span>
    </span>
  );
}
