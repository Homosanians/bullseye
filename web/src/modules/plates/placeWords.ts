import type { TFunction } from 'i18next';
import type { StaticPlace } from '../../api/types';

/** The nine parts of a picture in words, by row (top, middle, bottom) and column (left, centre, right). */
const spots = (t: TFunction): readonly (readonly string[])[] => [
  [
    t('plates.staticPlaces.at.topLeft'),
    t('plates.staticPlaces.at.top'),
    t('plates.staticPlaces.at.topRight'),
  ],
  [
    t('plates.staticPlaces.at.left'),
    t('plates.staticPlaces.at.centre'),
    t('plates.staticPlaces.at.right'),
  ],
  [
    t('plates.staticPlaces.at.bottomLeft'),
    t('plates.staticPlaces.at.bottom'),
    t('plates.staticPlaces.at.bottomRight'),
  ],
];

/** Which third of the picture a centre lies in: 0, 1 or 2. */
const third = (centre: number) => (centre < 1 / 3 ? 0 : centre > 2 / 3 ? 2 : 1);

/**
 * Where a static place is on its camera's picture, in words ("Top right, about 20% wide"): the
 * third its centre lies in across and down, and its width as a whole percent of the picture's,
 * at least 1. Said beside the snapshot, and in its place when there is none.
 */
export function placeWords(t: TFunction, box: StaticPlace['box']): string {
  const where =
    spots(t)[third(box.y + box.height / 2)]?.[third(box.x + box.width / 2)] ??
    t('plates.staticPlaces.at.centre');
  return t('plates.staticPlaces.where', {
    where,
    width: Math.max(1, Math.round(box.width * 100)),
  });
}
