import { eventReaderOf } from '../../events/liveEvents';
import { expect, test } from 'vitest';
import { clientWithAnswers } from '../../api/testClient';
import type { EventHit } from '../../api/types';
import { FAKE_ALERTS } from '../../feed/feedFakeBox';
import { daysOf } from './EventResults';
import { eventsHref } from '../events/eventsAddress';
import { parseSearch } from './searchAddress';
import { searchPage } from './useEventSearch';

test('search offers alerts detections and all events', async () => {
  // An old address keeps the choice, All events when it named none; the Events page writes it.
  const alerts = parseSearch('tab=events&range=24h&show=alerts').events;
  expect(alerts.show).toBe('alerts');
  // Alerts is no fixed list any more: the Events page writes Detections.
  expect(eventsHref('alerts', alerts)).toContain('show=detections');
  const all = parseSearch('tab=events&range=24h').events;
  expect(all.show).toBeUndefined();
  expect(eventsHref('all', all)).toContain('show=all');

  // Alerts and Detections read the feed, under the cameras and the types chosen.
  const { api, requests } = clientWithAnswers({
    'GET feed': { items: FAKE_ALERTS, next: 'a-normal' },
    'GET search/events': { items: [] },
  });
  const page = await searchPage(
    eventReaderOf(api),
    { show: 'alerts' },
    {
      from: '2026-11-05T00:00:00.000Z',
      cameras: ['gate'],
      types: ['server_analytics.person'],
      limit: 50,
    },
  );
  const asked = new URL(requests[0]?.url ?? '', 'https://box.example').searchParams;
  expect(asked.get('show')).toBe('alerts');
  expect(asked.getAll('camera')).toEqual(['gate']);
  expect(asked.getAll('kind')).toEqual(['person']);
  expect(page.next).toBe('a-normal');
  expect(page.items[0]?.details.rule).toBe('Front door people');
  expect(page.items[0]?.event.cameraId).toBe('gate');
  // The urgent alert is marked so, the normal one not.
  expect(page.items.map((hit) => hit.urgency === 'critical')).toEqual(
    FAKE_ALERTS.map((row) => row.urgency === 'critical'),
  );

  // All events is the search of every event, as before.
  await searchPage(eventReaderOf(api), {}, { limit: 50 });
  expect(requests[1]?.url).toContain('search/events');
});

const hit = (id: string, start: string, urgent = false): EventHit => ({
  event: {
    id,
    source: 'server_analytics',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start,
    end: null,
    message: '',
  },
  details: { rule: null, objectClass: 'person', confidence: null, timeSource: null },
  footage: 'available',
  ...(urgent ? { urgency: 'critical' as const } : {}),
});

test('search alerts list the urgent ones first under urgent, then each day once, newest first', () => {
  const now = Date.parse('2026-11-05T12:00:00Z');
  // The feed's order: urgent first (a week ago, then today), then the others, newest first.
  const days = daysOf(
    [
      hit('u-old', '2026-10-29T10:00:00Z', true),
      hit('u-today', '2026-11-05T09:00:00Z', true),
      hit('today', '2026-11-05T11:00:00Z'),
      hit('yesterday', '2026-11-04T08:00:00Z'),
    ],
    now,
    'UTC',
  );
  expect(days.map((day) => day.heading)).toEqual(['Critical', 'Today', 'Yesterday']);
  expect(days[0]?.hits.map((one) => one.event.id)).toEqual(['u-old', 'u-today']);
  // A day comes once even when its results are apart in the list (a page of urgent ones between).
  const apart = daysOf(
    [
      hit('a', '2026-11-05T11:00:00Z'),
      hit('b', '2026-11-04T08:00:00Z'),
      hit('c', '2026-11-05T10:00:00Z'),
    ],
    now,
    'UTC',
  );
  expect(apart.map((day) => [day.heading, day.hits.length])).toEqual([
    ['Today', 2],
    ['Yesterday', 1],
  ]);
});

test('search alerts above the feed scope send no camera list', async () => {
  // More cameras than one list may name (64): every camera, as the feed's own scope does.
  const { api, requests } = clientWithAnswers({ 'GET feed': { items: [] } });
  const many = Array.from({ length: 65 }, (_, at) => `camera-${String(at)}`);
  await searchPage(eventReaderOf(api), { show: 'alerts' }, { cameras: many, limit: 50 });
  const asked = new URL(requests[0]?.url ?? '', 'https://box.example').searchParams;
  expect(asked.getAll('camera')).toEqual([]);
  await searchPage(
    eventReaderOf(api),
    { show: 'alerts' },
    { cameras: many.slice(0, 64), limit: 50 },
  );
  const fewer = new URL(requests[1]?.url ?? '', 'https://box.example').searchParams;
  expect(fewer.getAll('camera')).toHaveLength(64);
});
