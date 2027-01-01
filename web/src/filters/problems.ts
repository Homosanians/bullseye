import { ApiError } from '../api/client';
import { PROBLEM_FILTER_IN_USE, type FieldError } from '../api/types';
import { describeError } from '../screens/errors';

/**
 * Until the switch-over (F5b) a filter that is still an alert rule or a view is written through
 * its rule or view only: the filters routes answer 409 `filter-in-use`. Said calmly, not as an error.
 */
export const SWITCH_OVER_WORDS = 'Editing comes with the switch-over';
export const SWITCH_OVER_DETAIL =
  'This filter is still an alert rule or a view of the last release. It can be edited here once Bullseye has moved to filters.';

export const isFilterInUse = (failure: unknown) =>
  failure instanceof ApiError &&
  failure.status === 409 &&
  failure.problem.type === PROBLEM_FILTER_IN_USE;

/** The box will not do it whatever is asked again (403, 409): not a fault of the moment. */
export const isRefusedForGood = (failure: unknown) =>
  failure instanceof ApiError && (failure.status === 403 || failure.status === 409);

/** The server has no such filter: somebody deleted it. */
export const isGone = (failure: unknown) => failure instanceof ApiError && failure.status === 404;

/** A 422's field errors, or none. */
export function fieldErrorsOf(failure: unknown): FieldError[] {
  return failure instanceof ApiError && failure.status === 422
    ? (failure.problem.errors ?? [])
    : [];
}

/** A refusal in one line: the server's title, or the switch-over's words. */
export function refusalWords(failure: unknown): string {
  if (isFilterInUse(failure)) return SWITCH_OVER_WORDS;
  return describeError(failure).title;
}

/**
 * A follow rule's refusal: the box's own words of why that camera or filter cannot (autotrack off, a camera the
 * filter leaves out), else the refusal's title.
 */
export function followRuleRefusalWords(failure: unknown): string {
  if (failure instanceof ApiError) {
    const field = failure.problem.errors?.find(
      (error) => error.path === 'params.camera_id' || error.path === 'filterId',
    );
    if (field) return field.message;
  }
  return refusalWords(failure);
}

/** Field errors by their path (`channels`, `breakSeconds`). */
export function errorsByPath(errors: readonly FieldError[]): Record<string, string> {
  const byPath: Record<string, string> = {};
  for (const error of errors) {
    const path = error.path.replace(/\[\d+\]$/, '');
    byPath[path] ??= error.message;
  }
  return byPath;
}
