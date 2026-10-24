import { ArrowRight } from 'lucide-react';
import type { KeyboardEvent } from 'react';
import { Icon } from '../../../components/Icon';
import { navigate } from '../../../navigation';
import styles from '../settings.module.css';
import type { SearchAction } from './actions';

/** The results that are not a card of the global settings: they lead to a page, not to a row. */
export function ActionResults({
  actions,
  onLinkKey,
}: {
  actions: readonly SearchAction[];
  /** The arrow keys between the results' links. */
  onLinkKey: (event: KeyboardEvent<HTMLAnchorElement>) => void;
}) {
  if (actions.length === 0) return null;
  return (
    <ul className={styles.resultList} aria-label="Other settings found">
      {actions.map((action) => (
        <li key={action.id} className={styles.result}>
          <a
            href={action.href}
            className={styles.resultLink}
            data-search-result=""
            onKeyDown={onLinkKey}
            onClick={(event) => {
              event.preventDefault();
              // The search closes with the change of address, as for a card.
              navigate(action.href);
            }}
          >
            <span>{`${action.place ?? 'Cameras'} › ${action.label}`}</span>
            <Icon icon={ArrowRight} size="sm" />
          </a>
          <p className={styles.facts}>{action.where}</p>
        </li>
      ))}
    </ul>
  );
}
