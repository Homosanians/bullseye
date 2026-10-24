import { expect, test } from 'vitest';
import { MalformedResponseError, createApiClient } from './client';
import { isEventHit, isFootageDays } from './shapes';
import { clientWithAnswers } from './testClient';

/*
 * The Phase 1c methods of the client: the search with its repeated parameters, the footage days
 * and the address of a still; then the two guards.
 */

const WHEN = '2026-10-24T12:00:00.000Z';
const HIT = {
  event: {
    id: 'e1',
    source: 'onvif_profile_m',
    kind: 'person',
    cameraId: 'front-gate',
    severity: 'info',
    start: WHEN,
    end: null,
    message: 'Front Gate: person',
  },
  details: { rule: null, objectClass: 'person', confidence: 0.8, timeSource: 'camera' },
  footage: 'available',
};
const STREAMS = [
  { role: 'main', recordedMs: 86_400_000, holes: 0, droppedMs: 0, first: WHEN, last: WHEN },
  { role: 'sub', recordedMs: 0, holes: 0, droppedMs: 0, first: null, last: null },
];
const DAY = {
  date: '2026-10-24',
  start: '2026-10-24T00:00:00.000Z',
  end: '2026-10-25T00:00:00.000Z',
  streams: STREAMS,
};

test('a search sends each camera, source and type as its own parameter', async () => {
  const { api, requests } = clientWithAnswers({ 'GET search/events': { items: [] } });
  await api.searchEvents({
    cameras: ['front-gate', 'yard'],
    sources: ['system'],
    types: ['onvif_profile_m.person', 'onvif_profile_t.vendor.RuleEngine/CellMotion'],
    limit: 50,
  });
  const url = new URL(requests[0]?.url ?? '', 'https://box.example');
  expect(url.pathname).toBe('/api/v1/search/events');
  expect(url.searchParams.getAll('camera')).toEqual(['front-gate', 'yard']);
  expect(url.searchParams.getAll('source')).toEqual(['system']);
  expect(url.searchParams.getAll('type')).toEqual([
    'onvif_profile_m.person',
    'onvif_profile_t.vendor.RuleEngine/CellMotion',
  ]);
  expect(url.searchParams.get('limit')).toBe('50');
});

test('a search leaves out what is undefined or empty', async () => {
  const { api, requests } = clientWithAnswers({ 'GET search/events': { items: [] } });
  await api.searchEvents({ cameras: [], sources: undefined, from: undefined });
  expect(requests[0]?.url).toBe('/api/v1/search/events');
});

test('a search answer keeps its next cursor and its total', async () => {
  const { api } = clientWithAnswers({
    'GET search/events': { items: [], next: '0190a…', total: { count: 1000, more: true } },
  });
  const answer = await api.searchEvents({});
  expect(answer.next).toBe('0190a…');
  expect(answer.total).toEqual({ count: 1000, more: true });
});

test('a search answer with a hit is passed on whole', async () => {
  const { api } = clientWithAnswers({ 'GET search/events': { items: [HIT] } });
  expect((await api.searchEvents({})).items).toEqual([HIT]);
});

test('a search answer with a malformed hit is refused', async () => {
  const { api } = clientWithAnswers({
    'GET search/events': { items: [{ ...HIT, footage: 'maybe' }] },
  });
  await expect(api.searchEvents({})).rejects.toBeInstanceOf(MalformedResponseError);
});

test('footage days are asked for with the two dates', async () => {
  const { api, requests } = clientWithAnswers({
    'GET devices/{id}/footage/days': { zone: 'UTC', days: [DAY] },
  });
  const answer = await api.getFootageDays('front-gate', { from: '2026-10-24', to: '2026-10-24' });
  const url = new URL(requests[0]?.url ?? '', 'https://box.example');
  expect(url.pathname).toBe('/api/v1/devices/front-gate/footage/days');
  expect(url.searchParams.get('from')).toBe('2026-10-24');
  expect(url.searchParams.get('to')).toBe('2026-10-24');
  expect(answer.days).toHaveLength(1);
});

test('a still address is a same-origin media path with the moment in milliseconds', () => {
  const api = createApiClient({ baseUrl: '/api/v1' });
  expect(api.footageStillUrl('front-gate', 1_760_000_000_123)).toBe(
    '/api/v1/devices/front-gate/footage/still?at=1760000000123&stream=sub',
  );
  expect(api.footageStillUrl('front-gate', 1_760_000_000_123, 'main')).toBe(
    '/api/v1/devices/front-gate/footage/still?at=1760000000123&stream=main',
  );
});

test('the hit guard refuses a hit without a footage state', () => {
  expect(isEventHit(HIT)).toBe(true);
  const without: Record<string, unknown> = { ...HIT };
  delete without.footage;
  expect(isEventHit(without)).toBe(false);
  expect(isEventHit({ ...HIT, details: { ...HIT.details, timeSource: 'clock' } })).toBe(false);
});

test('the footage days guard refuses a day without both stream roles', () => {
  expect(isFootageDays({ zone: 'UTC', days: [DAY] })).toBe(true);
  const oneRole = { ...DAY, streams: [STREAMS[0]] };
  expect(isFootageDays({ zone: 'UTC', days: [oneRole] })).toBe(false);
  const twice = { ...DAY, streams: [STREAMS[0], STREAMS[0]] };
  expect(isFootageDays({ zone: 'UTC', days: [twice] })).toBe(false);
});
