import { useTranslation } from 'react-i18next';
import type { SmartSearchSimilar } from '../../api/types';
import { Chip } from '../../components/Chip';
import { kindWords } from '../../screens/search/searchWords';
import { formatDateTime } from '../../time/boxTime';
import styles from './smart_search.module.css';

/**
 * The object a "Find similar" search is by, over its results: what it was, its camera and when, in
 * one removable chip. Removing it ends the search by example. `source` null: it is no longer there.
 */
export function SimilarChip({
  source,
  cameraName,
  onRemove,
}: {
  source: SmartSearchSimilar | null;
  cameraName: (id: string) => string;
  onRemove: () => void;
}) {
  const { t } = useTranslation('smart_search');
  const label =
    source === null
      ? t('similar.chipGone')
      : t('similar.chip', {
          what: source.label === null ? t('similar.object') : kindWords(source.label),
          camera: cameraName(source.cameraId),
          when: formatDateTime(source.from),
        });
  return (
    <ul className={styles.rankedChips} aria-label={t('similar.chips')}>
      <li>
        <Chip label={label} onRemove={onRemove} />
      </li>
    </ul>
  );
}
