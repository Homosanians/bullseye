import type { TFunction } from 'i18next';

/*
 * The layers of an analysis replay's overlay, each with its own toggle (the panel's chips,
 * `ReplayLayerChips`). Weak detections are their own layer, off until switched on (owner's
 * answer 3, 2026-11-09); every other layer starts on.
 */

export interface ReplayLayers {
  /** Server motion: a light heat area over the changed cells. */
  motion: boolean;
  /** The detector's kept boxes, each in a solid line with its label and score. */
  detector: boolean;
  /** Boxes dropped before or by the tracker, dashed and muted, each with its reason. */
  dropped: boolean;
  /** Detections under Least score that the weak tracker kept. */
  weak: boolean;
  /** Track numbers, with their confirmed and reported marks. */
  tracks: boolean;
  /** The camera's zones, as outlines with their names. */
  zones: boolean;
}

export type ReplayLayer = keyof ReplayLayers;

/** The layers in the order the chips show them. */
export const REPLAY_LAYERS: readonly ReplayLayer[] = [
  'motion',
  'detector',
  'dropped',
  'weak',
  'tracks',
  'zones',
];

export const DEFAULT_REPLAY_LAYERS: ReplayLayers = {
  motion: true,
  detector: true,
  dropped: true,
  weak: false,
  tracks: true,
  zones: true,
};

/** A layer's name on its chip. */
export function layerWords(t: TFunction, layer: ReplayLayer): string {
  switch (layer) {
    case 'motion':
      return t('analysisReplay.layer.motion');
    case 'detector':
      return t('analysisReplay.layer.detector');
    case 'dropped':
      return t('analysisReplay.layer.dropped');
    case 'weak':
      return t('analysisReplay.layer.weak');
    case 'tracks':
      return t('analysisReplay.layer.tracks');
    case 'zones':
      return t('analysisReplay.layer.zones');
  }
}
