import { ApiError } from '../../api/client';
import { PROBLEM_MODULE_OFF, PROBLEM_VALIDATION } from '../../api/types';
import type { ModuleSearch } from '../../modules/searchFilters';

/**
 * What the person asked that Bullseye refused to search by, as the search's own field: a plate text
 * it cannot use (more than 32 characters, or nothing to look for), as an address made elsewhere can
 * hold. Said in one sentence with the way to take it out of the search, never in the box's own words.
 */
export type SearchRefusal = 'text';

/** The search field each refused path of `GET search/events` (its 422's `errors[].path`) names. */
const REFUSED: Readonly<Record<string, SearchRefusal>> = { text: 'text' };

/**
 * What the box refused to search by, or null for any other failure (said as one plain sentence with Try again).
 * Every field error is read: the one Bullseye can take out of the search is found wherever it stands.
 */
export function searchRefusalOf(error: unknown): SearchRefusal | null {
  if (!(error instanceof ApiError) || error.problem.type !== PROBLEM_VALIDATION) return null;
  for (const { path } of error.problem.errors ?? []) {
    const refused = REFUSED[path];
    if (refused !== undefined) return refused;
  }
  return null;
}

/**
 * The module the search needs that is off (409 `PROBLEM_MODULE_OFF` naming it: plate text or a list
 * while plates are off, a person or unknown faces while faces are off), or null. Said as that module
 * being off, with the way to its tab, never as something wrong with what was typed.
 */
export function searchModuleOff(error: unknown): string | null {
  if (!(error instanceof ApiError) || error.problem.type !== PROBLEM_MODULE_OFF) return null;
  return error.problem.module ?? null;
}

/** The search without what was refused (the plate text); near matches go with the text they were asked of. */
export function withoutRefused(search: ModuleSearch): ModuleSearch {
  const rest = { ...search };
  delete rest.text;
  delete rest.near;
  return rest;
}
