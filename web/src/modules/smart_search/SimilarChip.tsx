import { useTranslation } from 'react-i18next';
import type { SmartSearchSimilar } from '../../api/types';
import { Chip } from '../../components/Chip';
import { cx } from '../../components/cx';
import { ToggleChip } from '../../components/ToggleChip';
import { kindWords } from '../../screens/search/searchWords';
import { formatClock, formatDateWords } from '../../time/boxTime';
import styles from './smart_search.module.css';

/**
 * The object a "Find similar" search is by, over its results: what it was, its camera and when, in
 * one removable chip. Beside it, while the object is known, "All kinds" widens the search past its
 * label. `source` null: the box did not answer with it, `gone` saying whether it is no longer there.
 */
export function SimilarChip({
  source,
  gone = false,
  cameraName,
  onRemove,
  anyLabel = false,
  onAnyLabel,
}: {
  source: SmartSearchSimilar | null;
  gone?: boolean;
  cameraName: (id: string) => string;
  onRemove: () => void;
  anyLabel?: boolean;
  onAnyLabel?: (next: boolean) => void;
}) {
  const { t } = useTranslation('smart_search');
  const at = source === null ? 0 : Date.parse(source.from);
  const label =
    source === null
      ? gone
        ? t('similar.chipGone')
        : t('similar.chipUnread')
      : t('similar.chip', {
          what: source.label === null ? t('similar.object') : kindWords(source.label),
          camera: cameraName(source.cameraId),
          when: `${formatDateWords(at, { year: false })}, ${formatClock(at)}`,
        });
  return (
    <ul className={cx(styles.rankedChips, styles.similarChips)} aria-label={t('similar.chips')}>
      <li>
        <Chip label={label} onRemove={onRemove} />
      </li>
      {source?.label != null && source.notComparable === null && onAnyLabel !== undefined && (
        <li>
          <ToggleChip
            pressed={anyLabel}
            onPress={() => {
              onAnyLabel(!anyLabel);
            }}
          >
            {t('similar.anyLabel')}
          </ToggleChip>
        </li>
      )}
    </ul>
  );
}
