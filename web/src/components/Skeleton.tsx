import type { CSSProperties, ReactNode } from 'react';
import { cx } from './cx';
import styles from './Skeleton.module.css';
import { Status } from './Status';

export interface SkeletonProps {
  /**
   * `line` stands for a line of text (its height is the text's); `block` for a picture or a box,
   * sized by `width` and `height`; `round` for a pill or a dot.
   */
  shape?: 'line' | 'block' | 'round';
  /** A CSS length; a number is pixels. A line takes its parent's width when not given. */
  width?: number | string;
  height?: number | string;
  className?: string;
  style?: CSSProperties;
  /** On the video stage (a picture slot): dark on black, in both themes. */
  onStage?: boolean;
}

/**
 * One placeholder shape where data is on its way. It says nothing to a screen reader: put the
 * shapes of one place in a `SkeletonGroup`, which says what is loading. design-system/README.md ›
 * Skeleton.
 */
export function Skeleton({
  shape = 'line',
  width,
  height,
  className,
  style,
  onStage = false,
}: SkeletonProps) {
  return (
    <span
      className={cx(styles.bone, onStage && styles.boneOnStage, className)}
      data-shape={shape}
      data-testid="skeleton-bone"
      aria-hidden="true"
      style={{
        ...(width !== undefined ? { width } : {}),
        ...(height !== undefined ? { height } : {}),
        ...style,
      }}
    />
  );
}

export interface SkeletonGroupProps {
  /** What is loading, for a screen reader: "Loading events…". */
  label: string;
  /** The `Skeleton`s, laid out as the content they stand for, so nothing jumps when it comes. */
  children: ReactNode;
  className?: string;
}

/**
 * The skeleton of one place (a list, a table, a grid of cards): busy, with its label in a polite
 * status for a screen reader, and its shapes hidden from it.
 */
export function SkeletonGroup({ label, children, className }: SkeletonGroupProps) {
  return (
    <div className={cx(styles.group, className)} aria-busy="true" data-testid="skeleton-group">
      <Status className="sr-only">{label}</Status>
      <div aria-hidden="true">{children}</div>
    </div>
  );
}
