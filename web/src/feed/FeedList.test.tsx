import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiContext } from '../api/context';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import type { FeedRow } from '../api/types';
import { ZoneClock } from '../screens/zoneClock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { FAKE_ALERTS, FAKE_NOW, fakeFeedBox } from './feedFakeBox';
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

test('a rule named as its camera is said once, with how long it lasted', () => {
  // The grid names each row's camera; a rule named "Dune" on the camera Dune would read
  // "Dune / Dune · 12 s".
  const alert: FeedRow = {
    ...row('a-same', 1),
    show: 'alert',
    cameraId: 'dune',
    end: new Date(FAKE_NOW - HOUR + 12_000).toISOString(),
    ruleId: 'rule-dune',
    ruleName: 'Dune',
    priority: 'normal',
  };
  const other: FeedRow = { ...alert, id: 'a-other', ruleName: 'Gate vehicles', cameraId: 'gate' };
  render(
    <ApiContext value={fakeFeedBox().api}>
      <LiveSocketContext value={fakeSockets().create}>
        <FeedList
          show="alerts"
          rows={[alert, other]}
          cameraName={(id) => (id === 'dune' ? 'Dune' : 'Gate')}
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
  const [same, differs] = screen.getAllByTestId('feed-row') as [HTMLElement, HTMLElement];
  const words = (item: HTMLElement) =>
    (item.querySelector('button > span:last-child')?.textContent ?? '').match(/Dune/g) ?? [];
  expect(words(same)).toHaveLength(1);
  expect(within(same).getByTestId('feed-rule').textContent).toBe('Dune · 12 s');
  expect(within(same).queryByTestId('feed-camera')).toBeNull();
  const play = within(same).getByRole('button', { name: /Play$/ });
  expect(play.getAttribute('aria-label')?.match(/Dune/g)).toHaveLength(1);
  // A rule of another name keeps the camera's line.
  expect(within(differs).getByTestId('feed-camera').textContent).toBe('Gate');
});

test('an alert row offers edit its filter to an administrator only', async () => {
  vi.useRealTimers();
  const user = userEvent.setup();
  const list = (isAdmin: boolean) => (
    <ApiContext value={fakeFeedBox().api}>
      <AsAdmin me={{ ...ADMIN_ME, isAdmin }}>
        <LiveSocketContext value={fakeSockets().create}>
          <FeedList
            show="alerts"
            rows={FAKE_ALERTS}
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
      </AsAdmin>
    </ApiContext>
  );
  const view = render(list(true));
  await user.click(screen.getAllByRole('button', { name: 'More' })[0] as HTMLElement);
  const menu = await screen.findByRole('menu', { name: 'Alert' });
  expect(
    within(menu)
      .getAllByRole('menuitem')
      .map((item) => item.textContent),
  ).toEqual(['Why is this here?', 'Mute this rule for 1 h', 'Edit its filter']);
  await user.click(within(menu).getByRole('menuitem', { name: 'Edit its filter' }));
  expect(window.location.hash).toBe('#/events?filter=rule-door');
  view.unmount();

  render(list(false));
  await user.click(screen.getAllByRole('button', { name: 'More' })[0] as HTMLElement);
  expect(
    within(await screen.findByRole('menu', { name: 'Alert' })).queryByRole('menuitem', {
      name: 'Edit its filter',
    }),
  ).toBeNull();
  window.location.hash = '';
});
