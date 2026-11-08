import type { FieldSpec } from '../fieldSpecs';

/*
 * How the licence plates module's settings draw (1f D10). Where they go is its manifest's
 * `contributes` (`src/Bullseye.Control.Host/Modules/manifests/plates.json`); the bounds are the
 * catalogue's (`SettingCatalog.PlateMinConfidence`, `PlateMinHeight`).
 */
export const FIELDS: Readonly<Record<string, FieldSpec>> = {
  'analysis.plates': {
    control: 'onoff',
    label: 'Licence plates',
    keywords: [
      'plates',
      'licence plate',
      'license plate',
      'number plate',
      'anpr',
      'alpr',
      'lpr',
      'module',
    ],
  },
  'plates.min_confidence': {
    control: 'number',
    label: 'Minimum confidence',
    unit: '%',
    min: 50,
    max: 99,
    scale: 0.01,
    keywords: ['plates', 'plate reader', 'confidence', 'misreads', 'threshold', 'ocr'],
  },
  'plates.min_height': {
    control: 'number',
    label: 'Minimum plate height',
    unit: 'px',
    min: 8,
    max: 200,
    keywords: ['plates', 'plate size', 'small plates', 'pixels', 'distance'],
  },
};
