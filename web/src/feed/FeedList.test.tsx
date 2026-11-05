import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiContext } from '../api/context';
import type { FeedRow } from '../api/types';
import { ZoneClock } from '../screens/zoneClock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { FAKE_NOW, fakeFeedBox } from './feedFakeBox';
import { FeedList } from './FeedList';

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(FAKE_NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

const clock = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });
const HOUR = 3_600_000;

const row = (id: string, hoursAgo: number): FeedRow => ({
  id,
  show: 'detection',
  cameraId: 'gate',
  start: new Date(FAKE_NOW - hoursAgo * HOUR).toISOString(),
  end: null,
  eventId: `event-${id}`,
  objectId: `object-${id}`,
  reviewItemId: null,
  source: 'server_analytics',
  kind: null,
  label: 'person',
  score: 0.9,
  zones: [],
});

test('a day is listed once even when its rows are not side by side', () => {
  // Today, yesterday, then today again (a page that came in another order): one "Today", one
  // "Yesterday", newest day first, and every key unique.
  const rows = [row('t1', 1), row('y1', 26), row('t2', 2), row('y2', 30)];
  const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  render(
    <ApiContext value={fakeFeedBox().api}>
      <LiveSocketContext value={fakeSockets().create}>
        <FeedList
          show="detections"
          rows={rows}
          cameraName="Gate"
          clock={clock}
          leadInMs={0}
          onPlay={vi.fn()}
          loading={false}
          done
          failed={false}
          onMore={vi.fn()}
          now={FAKE_NOW}
          day={null}
          onWhy={vi.fn()}
          onMute={vi.fn()}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  const days = screen.getAllByTestId('feed-day').map((day) => day.textContent);
  expect(days).toEqual(['Today', 'Yesterday']);
  expect(screen.getAllByTestId('feed-row')).toHaveLength(4);
  expect(errors.mock.calls.some((call) => String(call[0]).includes('same key'))).toBe(false);
  errors.mockRestore();
});
