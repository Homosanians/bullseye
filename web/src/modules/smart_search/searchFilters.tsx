import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { SMART_SEARCH_TEXT_MAX } from '../../api/types';
import { Collapsible } from '../../components/Collapsible';
import { InfoTip } from '../../components/InfoTip';
import { SearchField } from '../../components/SearchField';
import searchStyles from '../../screens/search/search.module.css';
import type { ModuleSearch, SearchFilterProps, SearchFiltersModule } from '../searchFilters';
import styles from './smart_search.module.css';

/**
 * The value with its sentence, or without one when none is asked; a new sentence keeps no phrase,
 * and takes the place of the object searched by.
 */
function withDescribe(value: ModuleSearch, describe: string): ModuleSearch {
  const rest = { ...value };
  delete rest.describe;
  delete rest.keep;
  if (describe === '') return rest;
  delete rest.similar;
  delete rest.anyLabel;
  return { ...rest, describe };
}

/**
 * Search's Description (1g Task 13): "Describe what you are looking for", a sentence ranked by
 * Smart search, its camera, zone and day words lifted into removable chips over the results (D16).
 * Asked on Enter or when the field is left; clearing it asks no sentence. At most 200 characters,
 * as the box takes.
 */
function Describe({ value, onChange }: SearchFilterProps) {
  const { t } = useTranslation('smart_search');
  const asked = value.describe ?? '';
  const [typed, setTyped] = useState(asked);
  // Another address (a link, Back, Clear filters) puts its sentence in the field.
  const [shown, setShown] = useState(asked);
  if (shown !== asked) {
    setShown(asked);
    setTyped(asked);
  }
  const ask = (text: string) => {
    const next = text.trim();
    if (next !== asked) onChange(withDescribe(value, next));
  };
  return (
    <Collapsible title={t('search.describeTitle')} defaultOpen className={searchStyles.filterGroup}>
      <form
        role="search"
        className={styles.describe}
        onSubmit={(event) => {
          event.preventDefault();
          ask(typed);
        }}
      >
        <SearchField
          label={t('search.describe')}
          placeholder={t('search.describe')}
          className={styles.describeField}
          maxLength={SMART_SEARCH_TEXT_MAX}
          value={typed}
          onChange={(event) => {
            setTyped(event.target.value);
            if (event.target.value === '') ask('');
          }}
          onBlur={() => {
            ask(typed);
          }}
        />
        <InfoTip about={t('search.describe')}>{t('search.describeHint')}</InfoTip>
      </form>
    </Collapsible>
  );
}

/*
 * `attribute` is not drawn on Search: the ranked route takes a saved filter's attribute conditions
 * (`filter`), not attribute picks of its own, so attributes are searched through a filter that
 * holds them (the filter editor's condition, Task 14). Choosing such a filter ranks its results.
 */
export const SEARCH_FILTERS: SearchFiltersModule['SEARCH_FILTERS'] = {
  describes: { Filter: Describe, fields: ['describe', 'keep', 'similar', 'anyLabel'] },
};
