import { useTranslation } from 'react-i18next';
import type { SmartSearchItem, SmartSearchReason } from '../../api/types';
import { InfoTip } from '../../components/InfoTip';
import { isRanked, reasonWords, reasonsInOrder } from './reasonWords';
import styles from './smart_search.module.css';

/**
 * A ranked result's second line (1g Task 13): its surest reason in a word and a score, and the
 * others behind an (i). An unranked item (no score: the other filters' answer alone) says so,
 * never a 0, and its reasons, if any, are behind the (i).
 */
export function ReasonLine({ item }: { item: SmartSearchItem }) {
  const { t } = useTranslation('core');
  const reasons = reasonsInOrder(item);
  const ranked = isRanked(item) && reasons.length > 0;
  const [first, ...rest] = reasons;
  const behind: SmartSearchReason[] = ranked ? rest : reasons;
  return (
    <>
      <span className={styles.reasonText}>
        {ranked && first !== undefined ? reasonWords(t, first) : t('rankedSearch.unranked')}
      </span>
      {behind.length > 0 && (
        <InfoTip about={t('rankedSearch.moreReasons')}>
          <ul className={styles.reasonList}>
            {behind.map((reason) => (
              <li key={`${reason.kind}:${reason.label}`}>{reasonWords(t, reason)}</li>
            ))}
          </ul>
        </InfoTip>
      )}
    </>
  );
}
