import type { FieldSpec, FieldWords } from '../fieldSpecs';
import formats from './plate-formats.json';

/** Country names in the UI's language; English for a language `Intl` does not take (the pseudo-locale). */
export function regionNames(language: string): Intl.DisplayNames {
  try {
    return new Intl.DisplayNames([language], { type: 'region' });
  } catch {
    return new Intl.DisplayNames(['en'], { type: 'region' });
  }
}

/** A format's kind in words: one literal catalog key per kind the formats schema allows. */
function kindWord({ t }: FieldWords, kind: string): string {
  switch (kind) {
    case 'car':
      return t('plates.formatKind.car');
    case 'motorcycle':
      return t('plates.formatKind.motorcycle');
    case 'trailer':
      return t('plates.formatKind.trailer');
    default:
      return kind;
  }
}

/**
 * The plate formats the reads may be fitted to, from the formats file (the server's own copy), in
 * the UI's language: each said by its country's name and its kind ("Russia, car"), so a new
 * country needs no code.
 */
export function formatChoices(words: FieldWords): readonly { value: string; label: string }[] {
  const regions = regionNames(words.language);
  return formats.formats.map((format) => ({
    value: format.id,
    label: words.t('plates.formatChoice', {
      country: regions.of(format.country) ?? format.country,
      kind: kindWord(words, format.kind),
    }),
  }));
}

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
    choices: formatChoices,
    empty: ({ t }) => t('plates.formatsEmpty'),
    keywords: ['plates', 'plate format', 'country', 'countries', 'foreign plates', 'region'],
  },
};
