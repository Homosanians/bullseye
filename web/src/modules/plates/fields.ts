import type { FieldSpec } from '../fieldSpecs';
import formats from './plate-formats.json';

/** A country's English name ("Russia"), from its ISO 3166-1 alpha-2 code: a new country needs no code. */
const REGIONS = new Intl.DisplayNames(['en'], { type: 'region' });

/**
 * The plate formats the reads may be fitted to, from the formats file (the server's own copy):
 * each said by its country and its kind, "Russia, car".
 */
export const FORMAT_CHOICES: readonly { value: string; label: string }[] = formats.formats.map(
  (format) => ({
    value: format.id,
    label: `${REGIONS.of(format.country) ?? format.country}, ${format.kind}`,
  }),
);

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
  'plates.formats': {
    control: 'ranked',
    label: 'Plate formats',
    choices: FORMAT_CHOICES,
    empty: 'None: every read is kept as unknown format',
    keywords: ['plates', 'plate format', 'country', 'countries', 'foreign plates', 'region'],
  },
};
