import {
  ArrowRightFromLine,
  AudioLines,
  CarFront,
  Fence,
  PawPrint,
  PersonStanding,
  Plug,
  ScanFace,
  ShieldAlert,
  createLucideIcon,
  type LucideIcon,
} from 'lucide-react';
import { kindLook, type KindIcon, type KindLook } from './eventKinds';
import styles from './EventGlyph.module.css';

/*
 * Our own pictograms where Lucide has none, on its 24 px grid with its stroke and round caps, so
 * they sit with the others: motion (a shape with speed lines trailing behind it), a number plate,
 * and the neutral dot of a kind this app has no picture for.
 */
const Motion = createLucideIcon({
  name: 'kind-motion',
  size: 24,
  node: [
    ['circle', { cx: '16', cy: '12', r: '5', key: 'body' }],
    ['path', { d: 'M3 8h6', key: 'line-1' }],
    ['path', { d: 'M1 12h7', key: 'line-2' }],
    ['path', { d: 'M3 16h6', key: 'line-3' }],
  ],
});

const Plate = createLucideIcon({
  name: 'kind-plate',
  size: 24,
  node: [
    ['rect', { x: '2', y: '7', width: '20', height: '10', rx: '2', key: 'plate' }],
    ['path', { d: 'M8 12h8', key: 'number' }],
    ['path', { d: 'M5 10v.01', key: 'bolt-1' }],
    ['path', { d: 'M19 14v.01', key: 'bolt-2' }],
  ],
});

const Dot = createLucideIcon({
  name: 'kind-dot',
  size: 24,
  node: [['circle', { cx: '12', cy: '12', r: '3', fill: 'currentColor', key: 'dot' }]],
});

/** One pictogram per kind, wherever the kind is drawn (conventional pictures). */
export const KIND_ICONS: Readonly<Record<KindIcon, LucideIcon>> = {
  dot: Dot,
  person: PersonStanding,
  vehicle: CarFront,
  animal: PawPrint,
  face: ScanFace,
  plate: Plate,
  lineCross: ArrowRightFromLine,
  intrusion: Fence,
  motion: Motion,
  tamper: ShieldAlert,
  sound: AudioLines,
  input: Plug,
};

interface EventGlyphProps {
  look: Pick<KindLook, 'icon' | 'fill' | 'tone'>;
  /** Plain motion is small. */
  small?: boolean;
  className?: string;
}

/** A source's swatch: a circle, outlined for the camera's basic alarms, filled for its analytics, tinted for Bullseye's. */
function Swatch({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 12 12" aria-hidden="true" focusable="false" className={className}>
      <circle cx="6" cy="6" r="4.5" />
    </svg>
  );
}

/**
 * The glyph of a source and kind: the pictogram says the kind, the source's swatch at its foot
 * (outlined, filled, tinted) the source, and the tone is a second cue only. The pictogram is never
 * filled: it stays whole for every source. Decorative: the control or the row around it says it
 * in words.
 */
export function EventGlyph({ look, small = false, className }: EventGlyphProps) {
  const Picture = KIND_ICONS[look.icon];
  return (
    <span
      aria-hidden="true"
      className={`${styles.kindGlyph}${className ? ` ${className}` : ''}`}
      data-kind-icon={look.icon}
      data-fill={look.fill}
      data-tone={look.tone}
      data-small={small ? '' : undefined}
    >
      <Picture
        aria-hidden="true"
        focusable="false"
        className={styles.kindGlyphPicture}
        strokeWidth={2}
      />
      <Swatch className={styles.kindGlyphSwatch} />
    </span>
  );
}

/** The swatch of a source alone (a legend line, a fold's sources), in the neutral tone. */
export function SourceGlyph({ source, small = false }: { source: string; small?: boolean }) {
  const { fill } = kindLook(source, '');
  return (
    <span
      aria-hidden="true"
      className={styles.sourceSwatch}
      data-fill={fill}
      data-small={small ? '' : undefined}
    >
      <Swatch className={styles.sourceSwatchCircle} />
    </span>
  );
}
