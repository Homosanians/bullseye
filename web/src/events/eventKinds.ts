import { kindLabel, sourceWords } from './eventWords';

/*
 * What a detection looks like wherever it is drawn as a mark: a pictogram for its kind, a fill for
 * its source, and a tone. No two sources are pooled into one look: the pictogram sits in its
 * source's swatch, an outlined ring for the alarms the camera raises itself (Profile T), a filled
 * disc for its own analytics (Profile M) and a tinted one for Bullseye's own detections, so the
 * source reads without colour; the pictogram says the kind, the same one for the same kind from
 * any source.
 */

/**
 * The pictogram of a kind, drawn by `EventGlyph`: a conventional picture a first time user knows,
 * and the neutral dot for a kind this app has no picture for.
 */
export type KindIcon =
  | 'dot'
  | 'person'
  | 'vehicle'
  | 'animal'
  | 'face'
  | 'plate'
  | 'lineCross'
  | 'intrusion'
  | 'motion'
  | 'tamper'
  | 'sound'
  | 'input';

/** How a source's marks are filled: an outlined ring, a filled disc, or a tinted one (a light fill of the tone). */
export type MarkFill = 'outlined' | 'filled' | 'tinted';

/** A colour from the design tokens (see `EventGlyph`). */
export type MarkTone =
  'neutral' | 'muted' | 'accent' | 'warning' | 'danger' | 'series2' | 'series3';

export interface KindLook {
  source: string;
  kind: string;
  /** "Person", or the kind in plain words when it is not one this app knows. */
  label: string;
  /** "Camera" (its alarms and analytics) or "Bullseye detections" (`eventWords`). */
  sourceLabel: string;
  icon: KindIcon;
  /** Outlined for the camera's basic alarms, filled for its analytics, tinted for Bullseye's. */
  fill: MarkFill;
  tone: MarkTone;
  /** Plain motion is frequent: its marks are small and muted. */
  quiet: boolean;
  /** False for a kind this app has no look for: it gets the neutral mark. */
  known: boolean;
}

const SOURCE_FILL: Readonly<Record<string, MarkFill>> = {
  onvif_profile_t: 'outlined',
  onvif_profile_m: 'filled',
  server_analytics: 'tinted',
};

interface Look {
  icon: KindIcon;
  tone: MarkTone;
}

const LOOKS: Readonly<Record<string, Readonly<Record<string, Look>>>> = {
  onvif_profile_t: {
    motion: { icon: 'motion', tone: 'muted' },
    tamper: { icon: 'tamper', tone: 'warning' },
    audio_alarm: { icon: 'sound', tone: 'danger' },
    io_input: { icon: 'input', tone: 'series2' },
  },
  onvif_profile_m: {
    person: { icon: 'person', tone: 'accent' },
    vehicle: { icon: 'vehicle', tone: 'series3' },
    face: { icon: 'face', tone: 'series2' },
    plate: { icon: 'plate', tone: 'warning' },
    line_cross: { icon: 'lineCross', tone: 'danger' },
    intrusion: { icon: 'intrusion', tone: 'danger' },
  },
  // Our detector's labels: the camera's pictogram and tone for the same kind, and the fill apart.
  server_analytics: {
    person: { icon: 'person', tone: 'accent' },
    vehicle: { icon: 'vehicle', tone: 'series3' },
    animal: { icon: 'animal', tone: 'series2' },
    // Tier-2 reads (plates, faces) take the camera's pictogram for the same kind.
    plate: { icon: 'plate', tone: 'warning' },
    face: { icon: 'face', tone: 'series2' },
  },
};

/** The look of a kind under its source; a kind this app does not know gets the neutral dot and its own words. */
export function kindLook(source: string, kind: string): KindLook {
  const found = LOOKS[source]?.[kind];
  return {
    source,
    kind,
    label: kindLabel(kind),
    sourceLabel: sourceWords(source),
    icon: found?.icon ?? 'dot',
    fill: SOURCE_FILL[source] ?? 'outlined',
    tone: found?.tone ?? 'neutral',
    quiet: source === 'onvif_profile_t' && kind === 'motion',
    known: found !== undefined,
  };
}

/** The camera's two sources, drawn as marks and grouped as Camera in the marks' legend. */
export const MARK_SOURCES = ['onvif_profile_t', 'onvif_profile_m'] as const;

export const isMarkSource = (source: string): boolean =>
  (MARK_SOURCES as readonly string[]).includes(source);

/** Bullseye's own detector: drawn beside the camera's sources as a group of its own, never in theirs. */
export const DETECTOR_SOURCE = 'server_analytics';

/**
 * Every source whose detections show as timeline marks and in the Detections list: the camera's
 * two and Bullseye's detector. Bullseye's plain motion (`server_motion`) is not a detection, and
 * the system's events are no marks.
 */
export const DRAWN_SOURCES = [...MARK_SOURCES, DETECTOR_SOURCE] as const;

export const isDrawnSource = (source: string): boolean =>
  (DRAWN_SOURCES as readonly string[]).includes(source);

/** Every kind with a look under a source, for the legend. */
export function knownKinds(source: string): string[] {
  return Object.keys(LOOKS[source] ?? {});
}
