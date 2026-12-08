import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FeedRow } from '../api/types';
import { EVENT_LEAD_IN_MS, playFromMs } from '../events/playFrom';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { WithTopBar } from '../test/withTopBar';
import { Live } from './Live';
import { getLivePrefs, setLivePrefs } from './live/livePrefs';

/*
 * "Events open their camera" (View options, this browser): a press on an event of the grid (a
 * mark of its timeline, a row of its Detections, the phone's Alerts) opens that camera at the
 * event, as before, by default. Off, the grid stays and every camera plays from that moment.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const EVENTS_KEY = 'bullseye.liveEventsOpenCamera';

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  setLivePrefs({ eventsOpenCamera: true });
  window.location.hash = '#/live';
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(private readonly callback: () => void) {}
      observe() {
        this.callback();
      }
      unobserve() {}
      disconnect() {}
    },
  );
  for (const side of ['clientHeight', 'clientWidth']) {
    Object.defineProperty(HTMLElement.prototype, side, { configurable: true, get: () => 624 });
  }
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
});

const pending = () => new Promise<ArrayBuffer>(() => undefined);

const DETECTION: FeedRow = {
  id: 'd1',
  show: 'detection',
  cameraId: 'yard',
  start: new Date(NOW - 5 * MINUTE).toISOString(),
  end: null,
  eventId: 'event-d1',
  objectId: 'object-d1',
  reviewItemId: null,
  source: 'server_analytics',
  kind: null,
  label: 'person',
  score: 0.9,
  zones: [],
  ruleId: null,
  ruleName: null,
  urgency: 'normal',
};

/** The grid of Gate and Yard, with one detection on Yard five minutes ago. */
function renderGrid() {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const sockets = fakeSockets();
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const url = new URL(input, 'http://box/');
    if (url.pathname.endsWith('/feed') && url.searchParams.get('from') !== null) {
      const from = Date.parse(url.searchParams.get('from') ?? '');
      const to = Date.parse(url.searchParams.get('to') ?? '');
      const at = Date.parse(DETECTION.start);
      const items =
        url.searchParams.getAll('camera').includes('yard') && at >= from && at < to
          ? [DETECTION]
          : [];
      return Response.json({ items });
    }
    const response = await box.fetch(input, init);
    if (!response.ok || !url.pathname.endsWith('/devices')) return response;
    const list = (await response.json()) as { items: { id: string }[] };
    return Response.json({
      ...list,
      items: list.items.filter((d) => d.id === 'gate' || d.id === 'yard'),
    });
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <WithTopBar>
            <LiveRoute />
          </WithTopBar>
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
}

const EVENT_AT = playFromMs(NOW - 5 * MINUTE, EVENT_LEAD_IN_MS);
const address = () => window.location.hash;

/** Presses the detection's mark on the grid's timeline, then its Play from here. */
async function playTheMark() {
  const user = userEvent.setup();
  await user.click(await screen.findByTestId('event-mark'));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: 'Play from here' }));
}

test('a fresh browser has events open their camera', async () => {
  window.localStorage.clear();
  vi.resetModules();
  const fresh = await import('./live/livePrefs');
  expect(fresh.getLivePrefs().eventsOpenCamera).toBe(true);
});

test('the choice is kept for this browser', () => {
  setLivePrefs({ eventsOpenCamera: false });
  expect(window.localStorage.getItem(EVENTS_KEY)).toBe('0');
  setLivePrefs({ eventsOpenCamera: true });
  expect(window.localStorage.getItem(EVENTS_KEY)).toBe('1');
});

test('View options on the grid have the switch, on at first, and turning it off keeps it', async () => {
  const user = userEvent.setup();
  renderGrid();
  await user.click(await screen.findByRole('button', { name: 'View options' }));
  const dialog = await screen.findByRole('dialog', { name: 'View options' });
  const browser = within(dialog).getByRole('group', { name: 'This browser' });
  const events = within(browser).getByRole('switch', { name: 'Events open their camera' });
  expect(events).toBeChecked();
  await user.click(events);
  expect(events).not.toBeChecked();
  expect(getLivePrefs().eventsOpenCamera).toBe(false);
});

test('with the switch on, an event of the grid opens its camera at the event', async () => {
  renderGrid();
  await playTheMark();
  await waitFor(() => {
    expect(address()).toBe(`#/live/yard?at=${EVENT_AT}`);
  });
});

test('with the switch off, an event keeps the grid and plays every camera from that moment', async () => {
  setLivePrefs({ eventsOpenCamera: false });
  renderGrid();
  await playTheMark();
  await waitFor(() => {
    expect(address()).toBe(`#/live?at=${EVENT_AT}`);
  });
  for (const name of ['Gate', 'Yard']) {
    expect(await screen.findByRole('figure', { name })).toHaveAttribute('data-mode', 'playback');
  }
});
