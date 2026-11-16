import type { FieldSpec } from '../fieldSpecs';

/*
 * How the smart search module's settings draw (1g D1). Where they go is its manifest's
 * `contributes` (`src/Bullseye.Control.Host/Modules/manifests/smart_search.json`); the bounds are
 * the catalogue's (`SettingLimits.MinSmartSearchConfidence`, `MaxSceneInterval`,
 * `MaxSmartSearchVectorDays`). The switch is on Settings › Modules, and a camera's own value is
 * its row in the camera's Detection group. The scene interval takes 0 (no scenes on a timer) or 60
 * seconds to an hour; the server refuses a value between. `smart_search.scene_event_gap` and
 * `smart_search.scene_change` (default 8, measured by the spike on light-normalised thumbnails) are
 * not contributed to any screen.
 */
export const FIELDS: Readonly<Record<string, FieldSpec>> = {
  'analysis.smart_search': {
    control: 'onoff',
    label: 'Smart search',
    keywords: [
      'search',
      'describe',
      'description',
      'colour',
      'color',
      'clothing',
      'sentence',
      'module',
    ],
  },
  'smart_search.min_confidence': {
    control: 'number',
    label: 'Minimum confidence',
    unit: '%',
    min: 20,
    max: 99,
    scale: 0.01,
    keywords: ['smart search', 'attributes', 'colour', 'color', 'confidence', 'threshold'],
  },
  'smart_search.scene_interval': {
    control: 'duration',
    label: 'Describe the whole picture every',
    min: 0,
    max: 3600,
    keywords: ['smart search', 'scenes', 'interval', 'parked', 'whole picture'],
  },
  'smart_search.vector_days': {
    control: 'number',
    label: 'Keep descriptions for',
    unit: 'days',
    min: 0,
    max: 3650,
    keywords: ['smart search', 'retention', 'vectors', 'embeddings', 'days', 'privacy'],
  },
};
