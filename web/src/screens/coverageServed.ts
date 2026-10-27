import { ApiError, type ApiClient } from '../api/client';

/*
 * Whether the box serves the recordings index (`GET devices/{id}/coverage`). A box that does not
 * serve the route answers 404 with the problem of a missing route; it is then not asked again
 * for as long as the page lives, by the dashboard or by the time scroller, however often they
 * are shown. A 404 for one camera (a camera removed meanwhile) says nothing about the others.
 */
const unserved = new WeakSet<ApiClient>();

/** The title of the control host's answer for an API route it does not have (`Problems.Missing`). */
export const ROUTE_MISSING_TITLE = 'The API route was not found';

/**
 * True for the answer of a server that does not have the route at all (an older server than the
 * app), told apart from a 404 for one missing item by the problem's title.
 */
export function isRouteMissing(error: unknown): boolean {
  return (
    error instanceof ApiError && error.status === 404 && error.problem.title === ROUTE_MISSING_TITLE
  );
}

export function coverageServed(api: ApiClient): boolean {
  return !unserved.has(api);
}

/** Notes a failed coverage call: only the missing route turns coverage off. */
export function coverageFailed(api: ApiClient, error: unknown): void {
  if (isRouteMissing(error)) unserved.add(api);
}
