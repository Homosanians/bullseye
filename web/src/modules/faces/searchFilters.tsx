import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FaceIdentitySummary } from '../../api/types';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { Collapsible } from '../../components/Collapsible';
import { Switch } from '../../components/Switch';
import { Truncate } from '../../components/Truncate';
import searchStyles from '../../screens/search/search.module.css';
import type { ModuleSearch, SearchFilterProps, SearchFiltersModule } from '../searchFilters';
import { useFacesAccess } from './access';

/**
 * Search's Person (1h Task 13): the people the user is shown (Bullseye shows only those with a
 * picture from a camera they may watch), any of those ticked: a face that named them, with its
 * word. Asked by id, so a renamed person stays asked. None to show (nobody enrolled, or a user
 * without the faces feature): no group at all.
 */
function PersonFilter({ value, onChange }: SearchFilterProps) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canView } = useFacesAccess();
  const [people, setPeople] = useState<readonly FaceIdentitySummary[]>([]);
  useEffect(() => {
    if (!canView) return;
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (alive) setPeople(found);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, canView]);
  const items = useMemo<CheckboxTreeItem[]>(
    () =>
      people.map((person) => ({
        id: person.id,
        label: <Truncate>{person.name}</Truncate>,
        title: person.name,
      })),
    [people],
  );
  if (!canView || items.length === 0) return null;
  return (
    <Collapsible
      title={t('faces.person')}
      description={t('faces.anyPerson')}
      defaultOpen
      className={searchStyles.filterGroup}
    >
      <CheckboxTree
        label={t('faces.person')}
        items={items}
        checked={new Set(value.people ?? [])}
        onChange={(checked) => {
          const rest = { ...value };
          delete rest.people;
          onChange(checked.size === 0 ? rest : { ...rest, people: [...checked] });
        }}
      />
    </Collapsible>
  );
}

/**
 * Search's Unknown faces (1h Task 13): a face that named no one, a suggestion too (a suggestion
 * is never a name). With people ticked, either. A switch that acts at once.
 */
function UnknownFacesFilter({ value, onChange }: SearchFilterProps) {
  const { t } = useTranslation('core');
  const { canView } = useFacesAccess();
  if (!canView) return null;
  return (
    <Collapsible title={t('faces.unknownTab')} defaultOpen className={searchStyles.filterGroup}>
      <Switch
        label={t('faces.onlyUnknown')}
        checked={value.unknownFaces === true}
        onChange={(unknownFaces) => {
          const rest: ModuleSearch = { ...value };
          delete rest.unknownFaces;
          onChange(unknownFaces ? { ...rest, unknownFaces: true } : rest);
        }}
      />
    </Collapsible>
  );
}

export const SEARCH_FILTERS: SearchFiltersModule['SEARCH_FILTERS'] = {
  person: { Filter: PersonFilter, fields: ['people'] },
  unknown_faces: { Filter: UnknownFacesFilter, fields: ['unknownFaces'] },
};
