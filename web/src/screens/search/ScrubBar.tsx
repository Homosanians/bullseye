import { useRef, useState, type PointerEvent as ReactPointerEvent } from 'react';
import { formatClock } from '../../time/boxTime';
import type { Span } from '../../video/playbackSchedule';
import { fractionOf, sliderTarget, timeAtFraction, type PlayWindow } from './clipWindow';
import styles from './search.module.css';

export interface ScrubBarProps {
  clip: PlayWindow;
  /** The moment the picture is at, or the one being dragged to. */
  valueMs: number;
  /** The parts of the window with no footage. */
  holes: readonly Span[];
  disabled?: boolean;
  /** While a drag goes on: the picture follows without starting playback over. */
  onPreview: (ms: number) => void;
  /** A click, the end of a drag or a key: play from here. */
  onSeek: (ms: number) => void;
}

const pct = (fraction: number) => `${String(fraction * 100)}%`;

/**
 * The scrub bar under the event player: the clip window, the event's span in the accent colour,
 * the holes of the recording hatched as on the timeline, what has been played and a handle. A
 * pointer (a finger too) seeks by a click or a drag; a hover says the time there. It is a slider
 * to the keyboard: arrows a second, Shift and an arrow ten, Home and End the clip's ends.
 */
export function ScrubBar({
  clip,
  valueMs,
  holes,
  disabled = false,
  onPreview,
  onSeek,
}: ScrubBarProps) {
  const track = useRef<HTMLDivElement>(null);
  const dragging = useRef(false);
  const [hover, setHover] = useState<number | null>(null);

  const timeAt = (clientX: number): number => {
    const box = track.current?.getBoundingClientRect();
    if (!box || box.width <= 0) return valueMs;
    return timeAtFraction(clip, (clientX - box.left) / box.width);
  };

  const down = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (disabled || event.button !== 0) return;
    dragging.current = true;
    try {
      event.currentTarget.setPointerCapture(event.pointerId);
    } catch {
      // A synthetic pointer (a test) has nothing to capture.
    }
    event.currentTarget.focus();
    onPreview(timeAt(event.clientX));
  };
  const move = (event: ReactPointerEvent<HTMLDivElement>) => {
    const at = timeAt(event.clientX);
    if (event.pointerType !== 'touch' || dragging.current) setHover(at);
    if (dragging.current) onPreview(at);
  };
  const up = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (!dragging.current) return;
    dragging.current = false;
    onSeek(timeAt(event.clientX));
    if (event.pointerType === 'touch') setHover(null);
  };

  const value = fractionOf(clip, valueMs);
  const eventFrom = clip.span === null ? 0 : fractionOf(clip, clip.span.startMs);
  const eventTo = clip.span === null ? 0 : fractionOf(clip, clip.span.endMs);
  const clock = (ms: number) => formatClock(ms, { seconds: true });

  return (
    <div
      ref={track}
      className={styles.scrub}
      role="slider"
      tabIndex={disabled ? -1 : 0}
      aria-label="Position in the clip"
      aria-disabled={disabled || undefined}
      aria-valuemin={clip.fromMs}
      aria-valuemax={clip.toMs}
      aria-valuenow={Math.round(valueMs)}
      aria-valuetext={clock(valueMs)}
      onPointerDown={down}
      onPointerMove={move}
      onPointerUp={up}
      onPointerCancel={() => {
        dragging.current = false;
        setHover(null);
      }}
      onPointerLeave={() => {
        if (!dragging.current) setHover(null);
      }}
      onKeyDown={(event) => {
        if (disabled) return;
        const target = sliderTarget(event.key, event.shiftKey, valueMs, clip);
        if (target === null) return;
        event.preventDefault();
        onSeek(target);
      }}
    >
      <div className={styles.scrubTrack} aria-hidden="true">
        {holes.map((hole) => (
          <span
            key={hole.startMs}
            className={styles.scrubHole}
            style={{
              left: pct(fractionOf(clip, hole.startMs)),
              width: pct(fractionOf(clip, hole.endMs) - fractionOf(clip, hole.startMs)),
            }}
          />
        ))}
        {clip.span !== null && (
          <span
            className={styles.scrubEvent}
            style={{ left: pct(eventFrom), width: pct(Math.max(0, eventTo - eventFrom)) }}
          />
        )}
        <span className={styles.scrubPlayed} style={{ width: pct(value) }} />
      </div>
      <span className={styles.scrubHandle} style={{ left: pct(value) }} aria-hidden="true" />
      {hover !== null && !disabled && (
        <span
          className={styles.scrubTip}
          style={{ left: pct(fractionOf(clip, hover)) }}
          aria-hidden="true"
        >
          {clock(hover)}
        </span>
      )}
    </div>
  );
}
