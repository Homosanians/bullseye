import { useTranslation } from 'react-i18next';
import type { FilterCondition, SavedFilter } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { Skeleton } from '../../components/Skeleton';
import { useFilters } from '../../filters/useFilters';
import { filterHref } from '../events/eventsAddress';

/** Whether the conditions hold a Mode condition, at the top or in one of their OR groups. */
export function checksMode(all: readonly FilterCondition[]): boolean {
  return all.some(
    (condition) =>
      condition.kind === 'mode' ||
      (condition.kind === 'any_of' && condition.groups.some((group) => checksMode(group))),
  );
}

/** The filters that check the mode, each once, in the lists' order (mine, then other users'). */
export function modeFilters(
  filters: readonly SavedFilter[],
  others: readonly SavedFilter[],
): SavedFilter[] {
  const seen = new Set<string>();
  return [...filters, ...others].filter((filter) => {
    if (seen.has(filter.id) || filter.conditions === null || !checksMode(filter.conditions.all)) {
      return false;
    }
    seen.add(filter.id);
    return true;
  });
}

/**
 * Settings › Modes, "Filters that check the mode" (spec 2026-11-23, card 3): a read-only list of
 * the filters with a Mode condition, each a link to its editor on Events. The filter decides what
 * matches; each user's delivery (quiet hours, Pause all) still applies after it.
 */
export function ModeFiltersCard() {
  const { t } = useTranslation('core');
  const { loaded, failed, filters, others, reload } = useFilters();
  const title = t('modes.filtersTitle');
  const listed = modeFilters(filters, others);
  return (
    <SettingGroup title={title} info={t('modes.filtersInfo')}>
      {!loaded ? (
        <Skeleton shape="line" width="60%" />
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
        <SettingNote>{t('modes.filtersNone')}</SettingNote>
      ) : (
        <ActionLinks label={title}>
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
