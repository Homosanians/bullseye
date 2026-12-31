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
  // Confirm that this database's configuration replaces what the recorder runs.
  'POST media/replace',
  // Where a camera with no PullPoint posts its Basic Notifications: the camera calls it, not this app.
  'POST camera-events/{subscriptionId}',
  // The body matching measurement: an admin starts and reads it through the API, with no card in the app yet.
  'POST faces/body-matching',
  'GET faces/body-matching',
  // Access tokens: an admin makes and manages them through the API, with no screen in the app yet.
  'GET access-tokens',
  'GET access-tokens/openapi.json',
  'POST access-tokens',
  'PUT access-tokens/{tokenId}/expiry',
  'POST access-tokens/{tokenId}/replacement',
  'DELETE access-tokens/{tokenId}',
];

/**
 * Routes this app already calls and the server does not serve yet. Each is listed until the
 * server serves it; the change that serves it removes its line.
 */
const NOT_YET_SERVED: readonly string[] = [
  // Live views and the order of All cameras.
  'GET live-views',
  'POST live-views',
  'POST live-views/{viewId}/duplicate',
  'PUT live-views/{viewId}',
  'DELETE live-views/{viewId}',
  'PUT live-views/order',
];

/** Routes this app builds from a module's manifest: each module that declares them serves them under its own prefix. */
const BY_MANIFEST = 'GET {module}/{things}';

test('every module whose lists, people or things a filter may name serves them under its own prefix', () => {
  const read = Object.values(
    import.meta.glob<{
      api: { prefix: string };
      contributes?: { filterConditions?: string[]; byName?: { read: string } };
    }>('../modules/*/manifest.json', { eager: true, import: 'default' }),
  ).flatMap(({ api, contributes }) => {
    const prefix = api.prefix.replace(/^\/api\/v1\//, '');
    return [
      ...(contributes?.filterConditions?.includes('list_match') ? [`${prefix}/lists`] : []),
      ...(contributes?.byName === undefined ? [] : [`${prefix}/${contributes.byName.read}`]),
    ];
  });
  expect(read.length).toBeGreaterThan(3);
  expect(serverRoutes()).toEqual(expect.arrayContaining(read.map((route) => `GET ${route}`)));
});

test('the face sightings take the query the client sends', () => {
  expect(queryOf('faces/sightings')).toEqual([
    'camera',
    'from',
    'to',
    'identity',
    'list',
    'unknown',
    'cursor',
    // A page of results' tracks, sent as `objects` (one `object` each).
    'object',
  ]);
});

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
    known.filter(
      (route) =>
        route !== BY_MANIFEST && !served.includes(route) && !NOT_YET_SERVED.includes(route),
    ),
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

test('the old alert rules and feed views routes are deprecated for one release, and only they', () => {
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
