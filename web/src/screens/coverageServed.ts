import { ApiError, type ApiClient } from '../api/client';

/*
 * Whether the box serves the recordings index (`GET devices/{id}/coverage`). A box that answers
 * 404 for the route does not serve it yet; it is then not asked again for as long as the page
 * lives, by the dashboard or by the time scroller, however often they are shown.
 */
const unserved = new WeakSet<ApiClient>();

export function coverageServed(api: ApiClient): boolean {
  return !unserved.has(api);
}

/** Notes a failed coverage call: a 404 means the route is not served. */
export function coverageFailed(api: ApiClient, error: unknown): void {
  if (error instanceof ApiError && error.status === 404) unserved.add(api);
}
