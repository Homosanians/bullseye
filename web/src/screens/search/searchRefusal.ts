import { ApiError } from '../../api/client';
import { PROBLEM_VALIDATION } from '../../api/types';
import type { ModuleSearch } from '../../modules/searchFilters';

/**
 * What the person asked that Bullseye refused to search by, as the search's own field: a plate text
 * it cannot use (more than 32 characters, or nothing to look for), as an address made elsewhere can
 * hold. Said in one sentence with the way to take it out of the search, never in the box's own words.
 */
export type SearchRefusal = 'text';

/** The search field each refused path of `GET search/events` (its 422's `errors[].path`) names. */
const REFUSED: Readonly<Record<string, SearchRefusal>> = { text: 'text' };

/** What the box refused to search by, or null for any other failure (said as one plain sentence with Try again). */
export function searchRefusalOf(error: unknown): SearchRefusal | null {
  if (!(error instanceof ApiError) || error.problem.type !== PROBLEM_VALIDATION) return null;
  const path = error.problem.errors?.[0]?.path;
  return path === undefined ? null : (REFUSED[path] ?? null);
}

/** The search without what was refused (the plate text); near matches go with the text they were asked of. */
export function withoutRefused(search: ModuleSearch): ModuleSearch {
  const rest = { ...search };
  delete rest.text;
  delete rest.near;
  return rest;
}
