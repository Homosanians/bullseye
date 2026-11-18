import type { RankedModule } from '../searchFilters';
import { RankedResults } from './RankedResults';
import { filterAsks } from './reasonWords';

/**
 * Smart search's results on Search (1g Task 13, D15): they take the list's place while a sentence
 * is asked, ranked best first, or while the saved filter shown holds an attribute or a sentence:
 * attributes are matched through a saved filter's conditions, newest first, or while an object is
 * searched by ("Find similar"). One result per object. Otherwise Search lists newest first as before.
 */
export const RANKED: RankedModule['RANKED'] = {
  asks: (search, filter) =>
    (search.describe ?? '') !== '' || (search.similar ?? '') !== '' || filterAsks(filter),
  Results: RankedResults,
};
