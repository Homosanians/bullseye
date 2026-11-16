import type { RankedModule } from '../searchFilters';
import { RankedResults } from './RankedResults';
import { filterRanks } from './reasonWords';

/**
 * Smart search's ranked results (1g Task 13): they take Search's results while a sentence is asked
 * or the saved filter shown holds an attribute or a sentence (D15), one result per object, best
 * first. Otherwise Search lists newest first as before.
 */
export const RANKED: RankedModule['RANKED'] = {
  asks: (search, filter) => (search.describe ?? '') !== '' || filterRanks(filter),
  Results: RankedResults,
};
