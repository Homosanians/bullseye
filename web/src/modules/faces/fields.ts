import type { FieldSpec } from '../fieldSpecs';

/*
 * How the face recognition module's settings draw (1h D1). Where they go is its manifest's
 * `contributes` (`src/Bullseye.Control.Host/Modules/manifests/faces.json`); the bounds are the
 * catalogue's (`SettingLimits.MinFaceMatchThreshold`, `MinFaceSize`). The switch is on Settings ›
 * Modules, and a camera's own value is its row in the camera's Detection group, as plates' is: the
 * core draws none of them. `faces.middle_tier` (auto, on, off) waits for a choice control here
 * (1h Task 14).
 */
export const FIELDS: Readonly<Record<string, FieldSpec>> = {
  'analysis.face_recognition': {
    control: 'onoff',
    label: 'Face recognition',
    keywords: ['faces', 'people', 'identify', 'recognise', 'biometric', 'module'],
  },
  'faces.match_threshold': {
    control: 'number',
    label: 'Match threshold',
    unit: '%',
    min: 20,
    max: 99,
    scale: 0.01,
    keywords: ['faces', 'face recognition', 'match', 'similarity', 'threshold', 'confidence'],
  },
  'faces.min_size': {
    control: 'number',
    label: 'Minimum face height',
    unit: 'px',
    min: 16,
    max: 400,
    keywords: ['faces', 'face size', 'small faces', 'pixels', 'distance'],
  },
};
