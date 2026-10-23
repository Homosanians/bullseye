import { useRef, type CSSProperties, type KeyboardEvent, type PointerEvent } from 'react';
import { cx } from './cx';
import styles from './SplitControl.module.css';

export const SPLIT_MIN = 10;
export const SPLIT_MAX = 90;
export const SPLIT_STEP = 5;

/** The nearest step inside the limits. */
export function clampShare(value: number): number {
  const stepped = Math.round(value / SPLIT_STEP) * SPLIT_STEP;
  return Math.min(SPLIT_MAX, Math.max(SPLIT_MIN, stepped));
}

/**
 * The share a pointer at `position` asks for on a bar that starts at `start` and is `size` long,
 * in percent, snapped to the steps and kept between the limits.
 */
export function shareAtPoint(position: number, start: number, size: number): number {
  if (size <= 0) return SPLIT_MIN;
  return clampShare(((position - start) / size) * 100);
}

/** The share after a key, or null for a key that does nothing. Right and up raise the share, left and down lower it. */
export function shareAfterKey(share: number, key: string): number | null {
  switch (key) {
    case 'ArrowRight':
    case 'ArrowUp':
      return clampShare(share + SPLIT_STEP);
    case 'ArrowLeft':
    case 'ArrowDown':
      return clampShare(share - SPLIT_STEP);
    case 'Home':
      return SPLIT_MIN;
    case 'End':
      return SPLIT_MAX;
    default:
      return null;
  }
}

export interface SplitControlProps {
  /** Names the handle: "History or quality". */
  label: string;
  /** The first block's share in percent, 10 to 90. */
  value: number;
  onChange: (value: number) => void;
  /** The handle's value as read out: "30% high quality, about 4 days; low quality about 38 days". */
  valueText: string;
  firstLabel: string;
  secondLabel: string;
  /** Marks the control as refused. */
  invalid?: boolean;
  describedBy?: string;
  /** A smaller bar, without the block names, for a camera's own setting. */
  compact?: boolean;
  className?: string;
}

/**
 * A bar split in two blocks with a handle on the boundary: dragging it, or the arrow keys, moves the
 * share from 10 % to 90 % in steps of 5. Always horizontal, the first block on the left; the drag is
 * measured along the bar's width. `compact` is the smaller bar of a camera's own setting.
 */
export function SplitControl({
  label,
  value,
  onChange,
  valueText,
  firstLabel,
  secondLabel,
  invalid,
  describedBy,
  compact = false,
  className,
}: SplitControlProps) {
  const bar = useRef<HTMLDivElement>(null);
  const dragging = useRef<number | null>(null);

  const move = (event: PointerEvent) => {
    const box = bar.current?.getBoundingClientRect();
    if (!box) return;
    const next = shareAtPoint(event.clientX, box.left, box.width);
    if (next !== value) onChange(next);
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const next = shareAfterKey(value, event.key);
    if (next === null) return;
    event.preventDefault();
    if (next !== value) onChange(next);
  };

  return (
    <div
      ref={bar}
      className={cx(styles.split, compact && styles.compact, className)}
      style={{ '--share': `${value}%` } as CSSProperties}
      onPointerDown={(event) => {
        if (event.button !== 0 || !event.isPrimary) return;
        dragging.current = event.pointerId;
        event.currentTarget.setPointerCapture(event.pointerId);
        move(event);
      }}
      onPointerMove={(event) => {
        if (dragging.current === event.pointerId && event.isPrimary) move(event);
      }}
      onPointerUp={(event) => {
        if (dragging.current !== event.pointerId) return;
        dragging.current = null;
        if (event.currentTarget.hasPointerCapture(event.pointerId)) {
          event.currentTarget.releasePointerCapture(event.pointerId);
        }
      }}
      onPointerCancel={(event) => {
        if (dragging.current === event.pointerId) dragging.current = null;
      }}
      onLostPointerCapture={() => {
        dragging.current = null;
      }}
    >
      <div className={cx(styles.block, styles.first)}>
        <span className={styles.blockLabel}>
          <span className={styles.blockName}>{firstLabel} </span>
          {value}%
        </span>
      </div>
      <div className={cx(styles.block, styles.second)}>
        <span className={styles.blockLabel}>
          <span className={styles.blockName}>{secondLabel} </span>
          {100 - value}%
        </span>
      </div>
      <div
        role="slider"
        tabIndex={0}
        aria-orientation="horizontal"
        aria-label={label}
        aria-valuemin={SPLIT_MIN}
        aria-valuemax={SPLIT_MAX}
        aria-valuenow={value}
        aria-valuetext={valueText}
        aria-invalid={invalid ? true : undefined}
        aria-describedby={describedBy}
        className={styles.handle}
        onKeyDown={onKeyDown}
      >
        <span className={styles.grip} aria-hidden="true" />
      </div>
    </div>
  );
}
