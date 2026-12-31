import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ApiClient } from '../api/client';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { filterEditHref, namedFilterHref } from '../screens/events/eventsAddress';
import { useFilters } from './useFilters';
import styles from './NamedFilterAction.module.css';

/** Whether a filter asks for this thing and nothing else: no camera, no hours and no other name. */
function isOf(filter: SavedFilter, id: string): boolean {
  const [only, ...rest] = filter.conditions?.all ?? [];
  return (
    rest.length === 0 &&
    only?.kind === 'identity_match' &&
    only.identities.length === 1 &&
    only.identities[0] === id
  );
}

/** The reading in flight: a page of cards that open together asks once. */
const reading = new WeakMap<ApiClient, Promise<ReadonlySet<string>>>();

function followedBy(api: ApiClient): Promise<ReadonlySet<string>> {
  const asked = reading.get(api);
  if (asked !== undefined) return asked;
  const read = api
    .listMySubscriptions()
    .then((mine) => new Set(mine.map((one) => one.filterId)))
    // Not known is said as none: New filter always works, and Save is still the user's.
    .catch(() => new Set<string>())
    .finally(() => reading.delete(api));
  reading.set(api, read);
  return read;
}

/** The filters that notify me, asked only when `needed`; null while they are read. */
function useFollowed(needed: boolean): ReadonlySet<string> | null {
  const api = useApi();
  const [followed, setFollowed] = useState<ReadonlySet<string> | null>(null);
  useEffect(() => {
    if (!needed) return;
    let live = true;
    void followedBy(api).then((ids) => {
      if (live) setFollowed(ids);
    });
    return () => {
      live = false;
    };
  }, [api, needed]);
  return followed;
}

/**
 * Where a person or a vehicle is shown: New filter, which opens the editor with them ticked and
 * Notify me on. Once a filter of them alone notifies me it is Open filter, which opens that one to
 * change, so that a second press makes no second copy. For everyone who sees them, as everyone may
 * make filters.
 */
export function NamedFilterAction({ id, name }: { id: string; name: string }) {
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const { loaded, filters } = useFilters();
  const found = filters.filter(
    (filter) => filter.builtIn === null && (filter.module ?? null) === null && isOf(filter, id),
  );
  const followed = useFollowed(found.length > 0);
  // Which of the two it is, is not known before they are read: its line is kept for it.
  if (!loaded || (found.length > 0 && followed === null))
    return <p className={styles.namedFilter} />;
  const telling = found.filter((filter) => followed?.has(filter.id));
  const held = telling.find((filter) => filter.ownerUserId === me?.id) ?? telling[0];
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
            held === undefined ? namedFilterHref({ id, name }) : filterEditHref(held.id);
        }}
      >
        {held === undefined ? t('filters.newFilter') : t('filters.openFilter')}
      </Button>
    </p>
  );
}

export function freeName(name: string, _: readonly SavedFilter[], __: string | null): string {
  return name;
}
