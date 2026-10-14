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
  // Rename a device, and give a device whose login cannot be opened its login again (Task 25).
  'PATCH devices/{id}',
  'PUT devices/{id}/login',
  // Confirm that this database's configuration replaces what the recorder runs (Task 25).
  'POST media/replace',
  // One camera's settings with its overrides, read and changed (Task 27); the page has the global layer only.
  'GET devices/{id}/settings',
  'PATCH devices/{id}/settings',
];

/**
 * Routes this app already calls and the server does not serve yet. Each server task removes
 * its routes from this list; the list is empty when Phase 1 is done, and Task 28 says so.
 */
const NOT_YET_SERVED: readonly string[] = [
  'GET devices/{id}/coverage',
  'GET devices/{id}/segments',
  'GET discovery/cameras',
  'POST discovery/probe',
  'POST adoptions',
  'POST adoptions/manual',
  'PUT adoptions/{id}/roles',
  'POST adoptions/{id}/test',
  'POST adoptions/{id}/confirm',
  'DELETE adoptions/{id}',
  ...MEDIA_ROUTES,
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

test('nothing is listed as not served that is served', () => {
  const served = serverRoutes();
  expect(NOT_YET_SERVED.filter((route) => served.includes(route))).toEqual([]);
});
