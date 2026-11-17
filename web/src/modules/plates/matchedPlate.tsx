import type { TFunction } from 'i18next';
import type { ReactNode } from 'react';
import type { PlateRead } from '../../api/types';
import { HitMark } from '../../components/HitMark';
import { readText } from './readWords';

/**
 * A read's plate in its script with the part a search found marked: a part of
 * the plate, or a part one character off. The text is shown one character for one, so the box's
 * place in the stored text is the place here. The whole text, unmarked, without a part.
 */
export function MatchedPlate({
  read,
}: {
  read: Pick<PlateRead, 'text' | 'format' | 'script' | 'part'>;
}): ReactNode {
  const shown = readText(read);
  const part = read.part;
  const characters = Array.from(shown);
  if (!part || part.start < 0 || part.length <= 0 || part.start + part.length > characters.length) {
    return shown;
  }
  const end = part.start + part.length;
  return (
    <>
      {characters.slice(0, part.start).join('')}
      <HitMark>{characters.slice(part.start, end).join('')}</HitMark>
      {characters.slice(end).join('')}
    </>
  );
}

/**
 * How a search matched a read, in words: Similar characters, Part of the plate, or Near match (one
 * character off); null for an exact match or without a search. A near match always says so, so it
 * is never taken for the plate.
 */
export function matchWords(read: Pick<PlateRead, 'match'>, t: TFunction): string | null {
  switch (read.match) {
    case 'similar':
      return t('plates.matchSimilar');
    case 'near':
      return t('plates.matchNear');
    case 'part':
      return t('plates.matchPart');
    default:
      return null;
  }
}
