import { useTranslation } from 'react-i18next';
import { usePermissions } from '../api/permissions';
import { namedIn } from './filterDraft';
import { useFilters } from './useFilters';

/**
 * In the question before a person or a vehicle is deleted: what comes of the filters that name them.
 * Left out only when it is known that there is none, which only an administrator, who sees every
 * filter, can know.
 */
export function NamedFiltersStay({ id, name }: { id: string; name: string }) {
  const { t } = useTranslation('core');
  const { isAdmin } = usePermissions();
  const { loaded, failed, filters, lists } = useFilters();
  const known = isAdmin && loaded && !failed;
  const named = [...filters, ...lists.others].some((filter) =>
    namedIn('identity_match', filter.conditions?.all ?? []).includes(id),
  );
  return known && !named ? null : <>{t('filters.namedStay', { name })}</>;
}
