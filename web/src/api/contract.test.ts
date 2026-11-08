import { expect, test } from 'vitest';
import document from './openapi.json';
import { MEDIA_ROUTES, ROUTES } from './types';

/*
 * The server's OpenAPI document, generated from its code and checked in, against this app's
 * route map. A route the server has and this app does not know fails here; so does a route
 * this app calls and the server no longer has.
 */

const METHODS = ['get', 'post', 'put', 'patch', 'delete'];

/** "/api/v1/devices/{id}" with a "get" becomes "GET devices/{id}". */
function serverRoutes(): string[] {
  const paths = (document as { paths?: Record<string, Record<string, unknown>> }).paths ?? {};
  return Object.entries(paths).flatMap(([path, operations]) =>
    Object.keys(operations)
      .filter((method) => METHODS.includes(method))
      .map(
        (method) =>
          `${method.toUpperCase()} ${path.replace(/^\/?api\/v1\//, '').replace(/\.mp4$/, '')}`,
      ),
  );
}

/** Routes the API has for other clients and this app does not call. */
const API_ONLY: readonly string[] = [
  // Confirm that this database's configuration replaces what the recorder runs (Task 25).
  'POST media/replace',
  // The container's health check (Task 30): the image asks it, not this app.
  'GET health/ready',
  // Where a camera with no PullPoint posts its Basic Notifications (Task 36): the camera calls it, not this app.
  'POST camera-events/{subscriptionId}',
];

/**
 * Routes this app already calls and the server does not serve yet. Phase 1 is done: every
 * route it called was served (the video relay of Task 28 was the last). The Phase 1b routes are
 * listed until their server task lands; that task removes its own lines (the plan names the task
 * for each group).
 */
const NOT_YET_SERVED: readonly string[] = [
  // Phase 1j, Task 3: live views and the order of All cameras.
  'GET live-views',
  'POST live-views',
  'POST live-views/{viewId}/duplicate',
  'PUT live-views/{viewId}',
  'DELETE live-views/{viewId}',
  'PUT live-views/order',
  // Phase 1f: the tier-2 backlog (Task 9), the plates' reads,
  // pictures, lists and vehicles (Tasks 12 and 13) and the re-index job (Task 15).
  'GET tier2/backlog',
  'GET plates/reads',
  'GET plates/reads/{id}/crop',
  'GET plates/reads/{id}/context',
  'GET plates/lists',
  'POST plates/lists',
  'PUT plates/lists/{id}',
  'DELETE plates/lists/{id}',
  'GET plates/lists/{id}/members',
  'POST plates/lists/{id}/members',
  'DELETE plates/lists/{id}/members/{identityId}',
  'GET plates/vehicles',
  'POST plates/vehicles',
  'PUT plates/vehicles/{id}',
  'DELETE plates/vehicles/{id}',
  'POST reindex',
  'GET reindex/{id}',
  'GET reindex',
  // Phase 1h: face sightings (Task 6), lists, people and samples (Task 7), unknown groups (Task 8)
  // and calibration (Task 9), with the face pictures.
  'GET faces/sightings',
  'GET faces/sightings/{id}/crop',
  'POST faces/sightings/{id}/verdict',
  'GET faces/lists',
  'POST faces/lists',
  'PUT faces/lists/{id}',
  'DELETE faces/lists/{id}',
  'GET faces/lists/{id}/members',
  'POST faces/lists/{id}/members',
  'DELETE faces/lists/{id}/members/{identityId}',
  'GET faces/identities',
  'POST faces/identities',
  'GET faces/identities/{id}',
  'PUT faces/identities/{id}',
  'DELETE faces/identities/{id}',
  'POST faces/identities/{id}/samples',
  'DELETE faces/identities/{id}/samples/{sampleId}',
  'GET faces/identities/{id}/samples/{sampleId}/crop',
  'GET faces/unknown-groups',
  'POST faces/unknown-groups/{id}/name',
  'GET faces/unknown-groups/{id}/crop',
  'GET faces/calibration',
  'POST faces/calibration/accept',
];

const known: readonly string[] = [...ROUTES, ...MEDIA_ROUTES];

test('the document lists routes at all', () => {
  expect(serverRoutes()).toContain('POST session');
});

test('every route the server has is one this app knows', () => {
  expect(
    serverRoutes().filter((route) => !known.includes(route) && !API_ONLY.includes(route)),
  ).toEqual([]);
});

test('every route this app calls is one the server has', () => {
  const served = serverRoutes();
  expect(
    known.filter((route) => !served.includes(route) && !NOT_YET_SERVED.includes(route)),
  ).toEqual([]);
});

/** The query parameters the document gives one GET route. */
function queryOf(route: string): string[] {
  const paths = (document as { paths?: Record<string, Record<string, unknown>> }).paths ?? {};
  const get = paths[`/api/v1/${route}`]?.get as
    { parameters?: { name: string; in: string }[] } | undefined;
  return (get?.parameters ?? [])
    .filter((parameter) => parameter.in === 'query')
    .map((parameter) => parameter.name);
}

test('the footage lookups take the query the client sends', () => {
  expect(queryOf('devices/{id}/footage/next')).toEqual(['stream', 'after', 'count']);
  expect(queryOf('devices/{id}/footage/previous')).toEqual(['stream', 'before', 'count']);
  expect(queryOf('devices/{id}/footage/extent')).toEqual([]);
});

test('the feed and Search take a saved filter', () => {
  expect(queryOf('feed')).toContain('filter');
  expect(queryOf('search/events')).toContain('filter');
  expect(queryOf('notice-log')).toEqual(['user', 'before', 'limit']);
});

test('the old alert rules and feed views routes are deprecated for one release (R9), and only they', () => {
  const paths =
    (document as { paths?: Record<string, Record<string, { deprecated?: boolean }>> }).paths ?? {};
  const deprecated = Object.entries(paths).flatMap(([path, operations]) =>
    Object.entries(operations)
      .filter(([method, operation]) => METHODS.includes(method) && operation.deprecated === true)
      .map(([method]) => `${method.toUpperCase()} ${path.replace(/^\/?api\/v1\//, '')}`),
  );
  const old = serverRoutes().filter((route) => /^\w+ (alert-rules|feed-views)/.test(route));
  expect(old.length).toBeGreaterThan(0);
  expect(deprecated.sort()).toEqual(old.sort());
});

test('nothing is listed as not served that is served', () => {
  const served = serverRoutes();
  expect(NOT_YET_SERVED.filter((route) => served.includes(route))).toEqual([]);
});
