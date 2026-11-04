import { expect, test } from 'vitest';
import { clientWithAnswers } from '../../api/testClient';
import { FAKE_ALERTS } from '../../feed/feedFakeBox';
import { parseSearch, searchHref } from './searchAddress';
import { searchPage } from './useEventSearch';

test('search offers alerts detections and all events', async () => {
  // The address keeps the choice; All events, the default, is not written.
  const alerts = parseSearch('tab=events&range=24h&show=alerts').events;
  expect(alerts.show).toBe('alerts');
  expect(searchHref({ tab: 'events', events: alerts })).toContain('show=alerts');
  const all = parseSearch('tab=events&range=24h').events;
  expect(all.show).toBeUndefined();
  expect(searchHref({ tab: 'events', events: { ...all, show: 'all' } })).not.toContain('show=');

  // Alerts and Detections read the feed, under the cameras and the types chosen.
  const { api, requests } = clientWithAnswers({
    'GET feed': { items: FAKE_ALERTS, next: 'a-normal' },
    'GET search/events': { items: [] },
  });
  const page = await searchPage(
    api,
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

  // All events is the search of every event, as before.
  await searchPage(api, {}, { limit: 50 });
  expect(requests[1]?.url).toContain('search/events');
});
