import {
  Activity,
  ArrowRightFromLine,
  AudioLines,
  CarFront,
  Fence,
  PawPrint,
  Plug,
  ScanFace,
  ShieldAlert,
  createLucideIcon,
  type LucideIcon,
} from 'lucide-react';
import { isDrawnSource, kindLook, type KindIcon, type KindLook } from './eventKinds';
import styles from './EventGlyph.module.css';

/*
 * Our own pictograms where Lucide has none, on its 24 px grid with its stroke and round caps, so
 * they sit with the others: a walking person, motion (a shape with speed lines trailing behind it),
 * a number plate, and a generic event pictogram for a kind this app has no picture for.
 */

/**
 * A person walking to the right (a walking figure over a standing one): the
 * head, the torso leaning slightly forward, one arm forward and one back, the legs in a stride.
 * It spans the same height as Lucide's car front (y 5 to 20), not the whole grid (
 * the person stood taller than the vehicle beside it).
 */
export const Walking = createLucideIcon({
  name: 'kind-person-walking',
  size: 24,
  node: [
    ['circle', { cx: '14', cy: '6.6', r: '1.65', key: 'head' }],
    ['path', { d: 'M13 9.7l-2.4 4.9', key: 'torso' }],
    ['path', { d: 'M7 13.1l5.4-2.3 4.6 2.6', key: 'arms' }],
    ['path', { d: 'M5.5 19.6 8 17.4l2.5-2.6 3 2.6 1.5 2.6', key: 'legs' }],
  ],
});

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

/**
 * A kind this app has no picture for: a generic event pictogram, so every kind in a list has one and the column stays aligned.
 */
const Generic = Activity;

/** One pictogram per kind, wherever the kind is drawn (conventional pictures). */
export const KIND_ICONS: Readonly<Record<KindIcon, LucideIcon>> = {
  dot: Generic,
  person: Walking,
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
 * The glyph of a kind: its pictogram alone, in the kind's tone, never filled (
 * "Dots on the bottom right are cringe. Get rid of them. They make understanding the icon
 * harder"). The source is said in words where the event is (the dialog's Source row, the
 * filter). Decorative: the control or the row around it says it in words.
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

/**
 * A kind's glyph where a list names the kind (a Detections row, an event type's row, a filter's
 * kind): the camera's alarms and analytics, Bullseye's detections and Bullseye's motion have one;
 * any other source keeps the glyph's room, so the names stay in line.
 */
export function KindGlyphSlot({ source, kind }: { source: string; kind: string }) {
  // Bullseye's plain motion is no timeline mark, but a list names it like any kind, so it has the
  // motion pictogram there.
  if (source === 'server_motion') {
    return <EventGlyph look={{ ...kindLook(source, kind), icon: 'motion', tone: 'muted' }} />;
  }
  if (!isDrawnSource(source)) {
    return <span aria-hidden="true" className={styles.kindGlyphRoom} data-kind-room="" />;
  }
  return <EventGlyph look={kindLook(source, kind)} />;
}

/**
 * A kind's glyph on its picture (the picture strip, the phone's Alerts): a small badge at the
 * top left, on the translucent overlay that reads over any picture, the glyph in the overlay's
 * white. It lies over the picture's corner and leaves the picture whole; the time chip keeps the
 * bottom right and "+N" the top right.
 */
export function KindPictureBadge({ source, kind }: { source: string; kind: string }) {
  return (
    <span aria-hidden="true" className={styles.kindPictureBadge} data-kind-badge="">
      <EventGlyph look={kindLook(source, kind)} />
    </span>
  );
}
