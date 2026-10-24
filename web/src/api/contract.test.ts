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
  // Users, invites and one's own password change (1b Task 9): the server serves them; the web screens and
  // their client calls are Task 23, which moves these into ROUTES.
  'PUT session/password',
  'GET users',
  'POST users',
  'PATCH users/{userId}',
  'DELETE users/{userId}',
  'POST users/{userId}/invite',
  'PUT users/{userId}/password',
  'POST invites/inspect',
  'POST invites/accept',
];

/**
 * Routes this app already calls and the server does not serve yet. Phase 1 is done: every
 * route it called was served (the video relay of Task 28 was the last). The Phase 1b routes are
 * listed until their server task lands; that task removes its own lines (the plan names the task
 * for each group).
 */
const NOT_YET_SERVED: readonly string[] = [
  // Task 9: the signed-in user, users and invites.
  'PUT session/password',
  'GET users',
  'POST users',
  'PATCH users/{userId}',
  'DELETE users/{userId}',
  'POST users/{userId}/invite',
  'PUT users/{userId}/password',
  'POST invites/inspect',
  'POST invites/accept',
  // Task 10: the event log (Task 35 adds the kinds, Task 36 the camera event path).
  'GET events',
  'GET events/kinds',
  'GET events/stream',
  'GET devices/{id}/events',
  // Task 14: the audit log.
  'GET logs/audit',
  // Tasks 15, 16 and 17: notifications, the mail server and push.
  'GET notifications/rules',
  'PUT notifications/rules',
  'POST notifications/test',
  'GET notifications/push/key',
  'GET notifications/push/subscriptions',
  'POST notifications/push/subscriptions',
  'DELETE notifications/push/subscriptions/{subscriptionId}',
  'GET notifications/mail',
  'PUT notifications/mail',
  'DELETE notifications/mail',
  // Task 18: cases (Task 19 adds the shares).
  'GET cases',
  'POST cases',
  'GET cases/{caseId}',
  'PATCH cases/{caseId}',
  'DELETE cases/{caseId}',
  'POST cases/{caseId}/clips',
  'PATCH cases/{caseId}/clips/{clipId}',
  'DELETE cases/{caseId}/clips/{clipId}',
  'GET cases/{caseId}/download',
  // Task 19: share links and the shared case.
  'POST cases/{caseId}/shares',
  'DELETE cases/{caseId}/shares/{shareId}',
  'GET shared',
  'GET shared/clips/{clipId}/segments',
  'GET shared/clips/{clipId}/recordings/{start}',
  'POST shared/download',
  'GET shared/download',
  // Task 22: the network page.
  'GET network',
  'POST network/check',
  // Task 34: the box's time and the cameras' clocks.
  'GET time',
  'GET devices/{id}/clock',
  'POST devices/{id}/clock/sync',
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

test('nothing is listed as not served that is served', () => {
  const served = serverRoutes();
  expect(NOT_YET_SERVED.filter((route) => served.includes(route))).toEqual([]);
});
