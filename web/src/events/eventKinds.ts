import { kindLabel, sourceWords } from './eventWords';

/*
 * What a camera event looks like wherever it is drawn as a mark: a shape for its kind, filled or
 * outlined for its source, and a tone. The two camera sources are never pooled into one look:
 * the alarms the camera raises itself (Profile T) are drawn outlined and its own analytics
 * (Profile M) filled, so the source reads without colour; the shape says the kind.
 */

export type MarkShape =
  | 'dot'
  | 'circle'
  | 'triangle'
  | 'triangleDown'
  | 'diamond'
  | 'square'
  | 'hexagon'
  | 'bar'
  | 'cross'
  | 'wave';

/** A colour from the design tokens (see `EventGlyph`). */
export type MarkTone =
  'neutral' | 'muted' | 'accent' | 'warning' | 'danger' | 'series2' | 'series3';

export interface KindLook {
  source: string;
  kind: string;
  /** "Person", or the kind in plain words when it is not one this app knows. */
  label: string;
  /** "Camera": the group of the camera's alarms and analytics (`eventWords`). */
  sourceLabel: string;
  shape: MarkShape;
  /** Outlined for the camera's basic alarms, filled for its analytics. */
  filled: boolean;
  tone: MarkTone;
  /** Plain motion is frequent: its marks are small and muted. */
  quiet: boolean;
  /** False for a kind this app has no look for: it gets the neutral mark. */
  known: boolean;
}

const FILLED_SOURCE: Readonly<Record<string, boolean>> = {
  onvif_profile_t: false,
  onvif_profile_m: true,
};

interface Look {
  shape: MarkShape;
  tone: MarkTone;
}

const LOOKS: Readonly<Record<string, Readonly<Record<string, Look>>>> = {
  onvif_profile_t: {
    motion: { shape: 'wave', tone: 'muted' },
    tamper: { shape: 'triangle', tone: 'warning' },
    audio_alarm: { shape: 'diamond', tone: 'danger' },
    io_input: { shape: 'square', tone: 'series2' },
  },
  onvif_profile_m: {
    person: { shape: 'circle', tone: 'accent' },
    vehicle: { shape: 'square', tone: 'series3' },
    face: { shape: 'hexagon', tone: 'series2' },
    plate: { shape: 'bar', tone: 'warning' },
    line_cross: { shape: 'cross', tone: 'danger' },
    intrusion: { shape: 'triangleDown', tone: 'danger' },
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
    shape: found?.shape ?? 'dot',
    filled: FILLED_SOURCE[source] ?? false,
    tone: found?.tone ?? 'neutral',
    quiet: source === 'onvif_profile_t' && kind === 'motion',
    known: found !== undefined,
  };
}

/** The sources whose events are drawn as marks on the timeline. System events are not camera marks. */
export const MARK_SOURCES = ['onvif_profile_t', 'onvif_profile_m'] as const;

export const isMarkSource = (source: string): boolean =>
  (MARK_SOURCES as readonly string[]).includes(source);

/** Every kind with a look under a source, for the legend. */
export function knownKinds(source: string): string[] {
  return Object.keys(LOOKS[source] ?? {});
}
