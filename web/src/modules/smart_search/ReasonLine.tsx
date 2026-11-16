import { useTranslation } from 'react-i18next';
import type { SmartSearchItem } from '../../api/types';
import { InfoTip } from '../../components/InfoTip';
import { reasonWords, reasonsInOrder } from './reasonWords';
import styles from './smart_search.module.css';

/**
 * A result's reason line (1g Task 13): its surest reason in a word and a score ("Top colour: red,
 * strong 0.91"), the others behind an (i). An unranked item that a saved filter's attributes
 * matched says its attribute the same way; the list's order note says it is newest first. One with
 * no reason at all says "Not ranked: matches your other filters", never a 0.
 */
export function ReasonLine({ item }: { item: SmartSearchItem }) {
  const { t } = useTranslation('smart_search');
  const [first, ...rest] = reasonsInOrder(item);
  return (
    <>
      <span className={styles.reasonText}>
        {first === undefined ? t('search.unranked') : reasonWords(t, first)}
      </span>
      {rest.length > 0 && (
        <InfoTip about={t('search.moreReasons')}>
          <ul className={styles.reasonList}>
            {rest.map((reason) => (
              <li key={`${reason.kind}:${reason.label}`}>{reasonWords(t, reason)}</li>
            ))}
          </ul>
        </InfoTip>
      )}
    </>
  );
}
