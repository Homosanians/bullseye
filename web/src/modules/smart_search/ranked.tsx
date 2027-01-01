import { lazyPart } from '../../screens/lazyPart';
import type { RankedModule } from '../searchFilters';
import { filterAsks } from './reasonWords';

/*
 * The results are drawn on Events only, while a smart search is asked: their code is not in the
 * first download (Live's feed lists the module's filters, not its results) but loads then.
 */
const RankedResults = lazyPart(async () => ({
  default: (await import('./RankedResults')).RankedResults,
}));

/**
 * Smart search's results on Search: they take the list's place while a sentence
 * is asked, ranked best first, or while the saved filter shown holds an attribute or a sentence:
 * attributes are matched through a saved filter's conditions, newest first, or while an object is
 * searched by ("Find similar"). One result per object. Otherwise Search lists newest first as before.
 */
export const RANKED: RankedModule['RANKED'] = {
  asks: (search, filter) =>
    (search.describe ?? '') !== '' || (search.similar ?? '') !== '' || filterAsks(filter),
  Results: RankedResults,
};
