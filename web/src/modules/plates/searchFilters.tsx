import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { PlateList } from '../../api/types';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { Collapsible } from '../../components/Collapsible';
import { InfoTip } from '../../components/InfoTip';
import { SearchField } from '../../components/SearchField';
import { Switch } from '../../components/Switch';
import { Truncate } from '../../components/Truncate';
import searchStyles from '../../screens/search/search.module.css';
import type { ModuleSearch, SearchFilterProps, SearchFiltersModule } from '../searchFilters';
import readStyles from './plateReads.module.css';

/** The longest plate text the box searches (its `text_match`'s 32): the field takes no more. */
const TEXT_MAX_LENGTH = 32;

/** Whether a text asks anything: a letter, a digit or a `?` (a `*` alone is every read). */
const asks = (text: string) => /[\p{L}\p{N}?]/u.test(text);

/** The value with its text, or without one when none is asked. */
function withText(value: ModuleSearch, text: string): ModuleSearch {
  const rest = { ...value };
  delete rest.text;
  return asks(text) ? { ...rest, text } : rest;
}

/**
 * Search's Plate: a plate's text, `?` one character and `*` any run, said in its (i)
 * with the similar characters the box finds alike (always on) and the one-character-off reads it
 * finds without a wildcard. Asked on Enter or when the field is left, as the Plates screen's
 * search; clearing the field asks no plate.
 */
function PlateText({ value, onChange }: SearchFilterProps) {
  const { t } = useTranslation('core');
  const asked = value.text ?? '';
  const [typed, setTyped] = useState(asked);
  // Another address (a link, Back, Clear filters) puts its plate in the field.
  const [shown, setShown] = useState(asked);
  if (shown !== asked) {
    setShown(asked);
    setTyped(asked);
  }
  const ask = (text: string) => {
    const next = withText(value, text.trim());
    if ((next.text ?? '') !== asked) onChange(next);
  };
  return (
    <Collapsible title={t('plates.plate')} defaultOpen className={searchStyles.filterGroup}>
      <form
        role="search"
        className={readStyles.toolbar}
        onSubmit={(event) => {
          event.preventDefault();
          ask(typed);
        }}
      >
        <SearchField
          label={t('plates.plate')}
          placeholder={t('plates.searchHint')}
          className={readStyles.search}
          maxLength={TEXT_MAX_LENGTH}
          value={typed}
          onChange={(event) => {
            setTyped(event.target.value);
            if (event.target.value === '') ask('');
          }}
          onBlur={() => {
            ask(typed);
          }}
        />
        <InfoTip about={t('plates.plate')}>{t('plates.filterHint')}</InfoTip>
      </form>
      {/* Near matches are asked for, never shown unasked (2026-11-17 review); the switch acts at once. */}
      <Switch
        label={t('plates.showNear')}
        checked={value.near === true}
        onChange={(near) => {
          const rest = { ...value };
          delete rest.near;
          onChange(near ? { ...rest, near: true } : rest);
        }}
      />
    </Collapsible>
  );
}

/**
 * Search's List: the plate lists there are, a read on any of those ticked. None to
 * show (no list yet, or a user who may not read the lists): no group at all.
 */
function PlateLists({ value, onChange }: SearchFilterProps) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [lists, setLists] = useState<readonly PlateList[]>([]);
  useEffect(() => {
    let alive = true;
    api.listPlateLists().then(
      (found) => {
        if (alive) setLists(found);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api]);
  const items = useMemo<CheckboxTreeItem[]>(
    () =>
      lists.map((list) => ({
        id: list.id,
        label: <Truncate>{list.name}</Truncate>,
        title: list.name,
      })),
    [lists],
  );
  if (items.length === 0) return null;
  return (
    <Collapsible
      title={t('plates.list')}
      description={t('plates.anyList')}
      defaultOpen
      className={searchStyles.filterGroup}
    >
      <CheckboxTree
        label={t('plates.list')}
        items={items}
        checked={new Set(value.lists ?? [])}
        onChange={(checked) => {
          const rest = { ...value };
          delete rest.lists;
          onChange(checked.size === 0 ? rest : { ...rest, lists: [...checked] });
        }}
      />
    </Collapsible>
  );
}

export const SEARCH_FILTERS: SearchFiltersModule['SEARCH_FILTERS'] = {
  plate_text: { Filter: PlateText, fields: ['text', 'near'] },
  plate_list: { Filter: PlateLists, fields: ['lists'] },
};
