import type { FieldSpec } from '../fieldSpecs';
import { useCalibrationNote } from './calibrationNote';

/*
 * How the face recognition module's settings draw (1h D1). Where they go is its manifest's
 * `contributes` (`src/Bullseye.Control.Host/Modules/manifests/faces.json`); the bounds are the
 * catalogue's (`SettingLimits.MinFaceMatchThreshold`, `MinFaceSize`, face vectors 0 to 3650 days).
 * All of them are on the module's tab, and a camera's own values are its block in the camera's
 * Detection group, as plates' are: the core draws none of them. Middle tier is read by face
 * analysis (1h Task 6) and face vectors by face retention (1h Task 8), so both are drawn (decision
 * 73). `analysis.unknown_face_days` is not drawn.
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
    // "Not calibrated yet" under it on the module's tab until a calibration is accepted (owner,
    // 2026-11-25); never on a camera's own row, and never in a match's words.
    useGlobalNote: useCalibrationNote,
    keywords: ['faces', 'face recognition', 'match', 'similarity', 'threshold', 'confidence'],
  },
  // Read by face analysis for every name's word (1h Task 9), so drawn; on the module's tab only, as
  // it is one value for every camera. Points of the same percent scale as the threshold above.
  'faces.high_margin': {
    control: 'number',
    label: 'High confidence margin',
    unit: '%',
    min: 1,
    max: 30,
    scale: 0.01,
    keywords: [
      'faces',
      'face recognition',
      'high',
      'likely',
      'confidence',
      'calibration',
      'margin',
    ],
  },
  'faces.min_size': {
    control: 'number',
    label: 'Minimum face height',
    unit: 'px',
    min: 16,
    max: 400,
    keywords: ['faces', 'face size', 'small faces', 'pixels', 'distance'],
  },
  'faces.middle_tier': {
    control: 'choice',
    label: 'Middle tier',
    options: () => [
      { value: 'auto', label: 'Automatic' },
      { value: 'on', label: 'On' },
      { value: 'off', label: 'Off' },
    ],
    keywords: ['faces', 'small faces', 'track', 're-identification', 'body', 'crops'],
  },
  // Its (i) is the catalogue's description: 0 keeps the vectors as long as their objects.
  'analysis.face_embedding_days': {
    control: 'number',
    label: 'Keep face vectors of unknown people for',
    unit: 'days',
    min: 0,
    max: 3650,
    keywords: [
      'faces',
      'face vectors',
      'embeddings',
      'unknown people',
      'retention',
      'days',
      'privacy',
    ],
  },
  // A face list without a break of its own follows it (1h Task 11); the bounds are the catalogue's
  // (`SettingLimits.MaxFaceListCooldown`, a day).
  'faces.list_cooldown': {
    control: 'duration',
    label: 'Break between pushes about one person',
    min: 0,
    max: 86_400,
    keywords: ['faces', 'face lists', 'cooldown', 'break', 'push', 'notifications', 'repeat'],
  },
};
