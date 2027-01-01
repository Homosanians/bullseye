import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ApiClient } from '../api/client';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import { FILTER_NAME_MAX, type SavedFilter } from '../api/types';
import { ActionLinks } from '../components/ActionLinks';
import { Button } from '../components/Button';
import { navigate } from '../navigation';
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

/**
 * The thing's name as a new filter's: with a number once a filter of mine has it ("Grey van 2"), as
 * two of my own may not be named alike. Another user's, a shared one and a list's take none of mine.
 */
export function freeName(name: string, filters: readonly SavedFilter[], me: string | null): string {
  const mine = new Set(
    filters
      .filter((filter) => filter.ownerUserId === me && me !== null)
      .map((filter) => filter.name.toLowerCase()),
  );
  const whole = name.trim().slice(0, FILTER_NAME_MAX).trimEnd();
  let free = whole;
  for (let number = 2; mine.has(free.toLowerCase()); number++) {
    const ending = ` ${String(number)}`;
    free = `${whole.slice(0, FILTER_NAME_MAX - ending.length).trimEnd()}${ending}`;
  }
  return free;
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
    <ActionLinks className={styles.namedFilter}>
      <Button
        variant="link"
        aria-label={
          held === undefined
            ? t('filters.newFilterFor', { name })
            : t('filters.openFilterFor', { name })
        }
        onClick={() => {
          navigate(
            held === undefined
              ? namedFilterHref({ id, name: freeName(name, filters, me?.id ?? null) })
              : filterEditHref(held.id),
          );
        }}
      >
        {held === undefined ? t('filters.newFilter') : t('filters.openFilter')}
      </Button>
    </ActionLinks>
  );
}
