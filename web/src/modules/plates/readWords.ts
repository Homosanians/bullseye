import type { TFunction } from 'i18next';
import type { PlateRead } from '../../api/types';
import { inScript, scriptOfFormat } from './formatRules';

/**
 * A read's plate format in words: its country's name in the user's language ("Russia"), "Own
 * format" for one of the admin's own without a country, "Unknown format" for a read that fits no
 * enabled format, nothing for a read stored before formats. Never a flag, a bare code or a
 * percentage.
 */
export function formatWords(
  read: Pick<PlateRead, 'country' | 'format'>,
  t: TFunction,
  regions: Pick<Intl.DisplayNames, 'of'>,
): string | null {
  if (typeof read.country === 'string' && read.country !== '') {
    return regions.of(read.country) ?? read.country;
  }
  if (typeof read.format === 'string' && read.format.startsWith('own-')) {
    return t('plates.ownFormat');
  }
  return read.format === 'unknown' ? t('plates.unknownFormat') : null;
}

/**
 * A read's text in its format's script (a Cyrillic plate shown in Cyrillic): the
 * script the read states, else the formats file's for its format; the text as read for Latin,
 * unknown and older reads. What is stored and searched stays the reader's Latin.
 */
export function readText(read: Pick<PlateRead, 'text' | 'format' | 'script'>): string {
  return inScript(read.text, read.script ?? scriptOfFormat(read.format));
}
