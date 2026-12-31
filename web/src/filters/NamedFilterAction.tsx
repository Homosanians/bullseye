import { useTranslation } from 'react-i18next';
import { usePermissions } from '../api/permissions';
import type { SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { filterHref, namedFilterHref } from '../screens/events/eventsAddress';
import { namedIn } from './filterDraft';
import { useFilters } from './useFilters';
import styles from './NamedFilterAction.module.css';

/** Whether a filter names this thing and nothing else, whatever cameras or times it keeps to. */
function namesOnly(filter: SavedFilter, id: string): boolean {
  const all = filter.conditions?.all ?? [];
  // In an OR group the filter would match without the thing too, so it is not the thing's filter.
  return (
    all.some(
      (condition) =>
        condition.kind === 'identity_match' &&
        condition.identities.length === 1 &&
        condition.identities[0] === id,
    ) &&
    namedIn('identity_match', all).length === 1 &&
    namedIn('list_match', all).length === 0
  );
}

/**
 * Where a person or a vehicle is shown: New filter, which opens the editor with them ticked and
 * Notify me on, or Open filter once a filter I may use names only them, so that a second press
 * makes no second copy. For everyone who sees them, as everyone may make filters.
 */
export function NamedFilterAction({ id, name }: { id: string; name: string }) {
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const { loaded, filters } = useFilters();
  // Which of the two it is, is not known before they are read: its line is kept for it.
  if (!loaded) return <p className={styles.namedFilter} />;
  const found = filters.filter(
    (filter) =>
      filter.builtIn === null && (filter.module ?? null) === null && namesOnly(filter, id),
  );
  const held = found.find((filter) => filter.ownerUserId === me?.id) ?? found[0];
  return (
    <p className={styles.namedFilter}>
      <Button
        variant="link"
        aria-label={
          held === undefined
            ? t('filters.newFilterFor', { name })
            : t('filters.openFilterFor', { name })
        }
        onClick={() => {
          window.location.hash =
            held === undefined ? namedFilterHref({ id, name }) : filterHref(held.id);
        }}
      >
        {held === undefined ? t('filters.newFilter') : t('filters.openFilter')}
      </Button>
    </p>
  );
}
