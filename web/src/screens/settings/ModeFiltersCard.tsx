import { ListFilter } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type { FilterCondition, SavedFilter } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { EmptyState } from '../../components/EmptyState';
import { SettingGroup } from '../../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { useFilters } from '../../filters/useFilters';
import { filterHref } from '../events/eventsAddress';
import { SuggestedSetup } from './SuggestedSetup';
import styles from './settings.module.css';

/** Whether the conditions hold a Mode condition, at the top or in one of their OR groups. */
export function checksMode(all: readonly FilterCondition[]): boolean {
  return all.some(
    (condition) =>
      condition.kind === 'mode' ||
      (condition.kind === 'any_of' && condition.groups.some((group) => checksMode(group))),
  );
}

/**
 * The filters that check the mode, in the list's order: the public ones and my own, the ones the
 * Events page opens. Other users' private filters are left out: they notify only their owner, and
 * Events has no editor for them.
 */
export const modeFilters = (filters: readonly SavedFilter[]): SavedFilter[] =>
  filters.filter((filter) => filter.conditions !== null && checksMode(filter.conditions.all));

/**
 * Settings › Modes, "Filters that check the mode" (2026-11-23, card 3): a read-only list of
 * the filters with a Mode condition, each a link to its editor on Events. The filter decides what
 * matches; each user's delivery (quiet hours, Pause all) still applies after it. Its foot is Set
 * up as suggested, once the filters are read.
 */
export function ModeFiltersCard() {
  const { t } = useTranslation('core');
  const { loaded, failed, filters, reload } = useFilters();
  const title = t('modes.filtersTitle');
  const listed = modeFilters(filters);
  return (
    <SettingGroup
      title={title}
      info={t('modes.filtersInfo')}
      {...(loaded && !failed
        ? { footer: <SuggestedSetup filters={filters} reload={reload} /> }
        : {})}
    >
      {!loaded ? (
        <SkeletonGroup label={title}>
          <Skeleton shape="line" width="60%" />
        </SkeletonGroup>
      ) : failed ? (
        <Callout
          tone="danger"
          action={
            <Button
              variant="link"
              onClick={() => {
                void reload();
              }}
            >
              {t('modes.tryAgain')}
            </Button>
          }
        >
          {t('modes.filtersUnread')}
        </Callout>
      ) : listed.length === 0 ? (
        <EmptyState icon={ListFilter} detail={t('modes.filtersNoneDetail')}>
          {t('modes.filtersNone')}
        </EmptyState>
      ) : (
        <ActionLinks label={title} className={styles.modeLinks}>
          {listed.map((filter) => (
            <a key={filter.id} href={filterHref(filter.id)}>
              {filter.name}
            </a>
          ))}
        </ActionLinks>
      )}
    </SettingGroup>
  );
}
