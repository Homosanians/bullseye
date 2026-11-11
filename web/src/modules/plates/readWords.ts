import type { TFunction } from 'i18next';
import type { PlateRead } from '../../api/types';

/**
 * A read's plate format in words: its country's name in the user's language ("Russia"), "Unknown
 * format" for a read that fits no enabled format, nothing for a read stored before formats. Never a
 * flag, a bare code or a percentage.
 */
export function formatWords(
  read: Pick<PlateRead, 'country' | 'format'>,
  t: TFunction,
  regions: Pick<Intl.DisplayNames, 'of'>,
): string | null {
  if (typeof read.country === 'string' && read.country !== '') {
    return regions.of(read.country) ?? read.country;
  }
  return read.format === 'unknown' ? t('plates.unknownFormat') : null;
}
