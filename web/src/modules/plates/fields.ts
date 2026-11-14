import type { FieldSpec, FieldWords } from '../fieldSpecs';
import { OwnFormatsRow } from './OwnFormats';
import { ownFormatsOf, unreadable } from './formatRules';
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

/** The words of a format's script, in a sentence ("needs a Cyrillic reader"): one ICU select. */
const scriptKey = (script: string) =>
  script === 'cyrillic' || script === 'greek' || script === 'kana' ? script : 'other';

/**
 * The plate formats the reads may be fitted to, from the formats file (the server's own copy), in
 * the UI's language: each said by its country's name and its kind ("Russia, car"), a part of a
 * country before it ("Texas, United States, car"), so a new country needs no code; then the
 * admin's own formats (`plates.own_formats`, as the page holds it), each by its name. A format
 * with letters the reader cannot give is listed but cannot be picked, its words saying why
 * ("Mongolia, car (needs a Cyrillic reader)"); one that leaves a country's letters out says so
 * ("Germany, car (Ä, Ö, Ü not read)").
 */
export function formatChoices(
  words: FieldWords,
): readonly { value: string; label: string; disabled?: boolean }[] {
  const regions = regionNames(words.language);
  const { t } = words;
  const reader = new Set(formats.reader.alphabet);
  const builtin = formats.formats.map((format) => {
    const country = regions.of(format.country) ?? format.country;
    const kind = kindWord(words, format.kind);
    const base =
      'subdivision' in format && typeof format.subdivision === 'string'
        ? t('plates.formatChoiceIn', {
            subdivision: format.subdivision.replace('-', '_'),
            country,
            kind,
          })
        : t('plates.formatChoice', { country, kind });
    const needsReader = Array.from(format.sets.map((set) => set.characters).join('')).some(
      (c) => !reader.has(c),
    );
    if (needsReader) {
      return {
        value: format.id,
        label: t('plates.needsReader', { format: base, script: scriptKey(format.script) }),
        disabled: true,
      };
    }
    const left = 'lettersLeftOut' in format ? format.lettersLeftOut : undefined;
    const forms = 'formsLeftOut' in format && format.formsLeftOut === true;
    return {
      value: format.id,
      label:
        typeof left === 'string'
          ? t('plates.lettersNotRead', { format: base, letters: Array.from(left).join(', ') })
          : forms
            ? t('plates.formsNotRead', { format: base })
            : base,
    };
  });
  const own = ownFormatsOf(words.value?.('plates.own_formats')).map((format) => {
    const missing = unreadable(format);
    return missing.length > 0
      ? {
          value: format.id,
          label: t('plates.needsReader', { format: format.name, script: scriptKey(format.script) }),
          disabled: true,
        }
      : { value: format.id, label: format.name };
  });
  return [...builtin, ...own];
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
  'plates.own_formats': {
    control: 'custom',
    label: 'Own plate formats',
    Row: OwnFormatsRow,
    keywords: [
      'plates',
      'plate format',
      'own format',
      'custom format',
      'mask',
      'alphabet',
      'cyrillic',
      'greek',
    ],
  },
};
