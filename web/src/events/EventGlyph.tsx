import { kindLook, type KindLook, type MarkShape } from './eventKinds';
import styles from './EventGlyph.module.css';

/** The outline of each shape in a 12 by 12 box. */
const PATHS: Readonly<Record<MarkShape, string>> = {
  dot: 'M6 4a2 2 0 1 0 0 4a2 2 0 1 0 0-4z',
  circle: 'M6 1.5a4.5 4.5 0 1 0 0 9a4.5 4.5 0 1 0 0-9z',
  triangle: 'M6 1.5L11 10.5H1z',
  triangleDown: 'M6 10.5L11 1.5H1z',
  diamond: 'M6 0.8L11.2 6L6 11.2L0.8 6z',
  square: 'M2 2H10V10H2z',
  hexagon: 'M6 0.8L10.5 3.4V8.6L6 11.2L1.5 8.6V3.4z',
  bar: 'M0.8 3.8H11.2V8.2H0.8z',
  cross: 'M4.6 1H7.4V4.6H11V7.4H7.4V11H4.6V7.4H1V4.6H4.6z',
  wave: 'M0.8 8.5L3.4 3.5L6 8.5L8.6 3.5L11.2 8.5',
};

interface EventGlyphProps {
  look: Pick<KindLook, 'shape' | 'fill' | 'tone'>;
  /** Plain motion is small. */
  small?: boolean;
  className?: string;
}

/**
 * The glyph of a source and kind: its shape says the kind, its fill (outlined, filled, tinted) the source, and
 * the tone is a second cue only. Decorative: the control or the row around it says it in words.
 */
export function EventGlyph({ look, small = false, className }: EventGlyphProps) {
  return (
    <svg
      viewBox="0 0 12 12"
      aria-hidden="true"
      focusable="false"
      className={`${styles.glyph}${className ? ` ${className}` : ''}`}
      data-shape={look.shape}
      data-fill={look.fill}
      data-tone={look.tone}
      data-small={small ? '' : undefined}
    >
      <path d={PATHS[look.shape]} />
    </svg>
  );
}

/** The swatch of a source alone: a circle, outlined for the camera's basic alarms, filled for its analytics, tinted for Bullseye's. */
export function SourceGlyph({ source, small = false }: { source: string; small?: boolean }) {
  const { fill } = kindLook(source, '');
  return <EventGlyph look={{ shape: 'circle', fill, tone: 'neutral' }} small={small} />;
}
