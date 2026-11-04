import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import { EVENT_LEAD_IN_MS } from '../../events/playFrom';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';
import { DETECTION_PAGE } from './useDetections';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const NAMES: Record<string, string> = { gate: 'Gate', yard: 'Yard', shed: 'Shed' };

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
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
  Object.defineProperty(HTMLElement.prototype, 'clientHeight', {
    configurable: true,
    get: () => 624,
  });
  Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
    configurable: true,
    get: () => 624,
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
});

function event(
  id: string,
  cameraId: string,
  minutesAgo: number,
  source = 'onvif_profile_m',
  kind = 'person',
): BoxEventModel {
  const start = NOW - minutesAgo * MINUTE;
  return {
    id,
    source,
    kind,
    cameraId,
    severity: 'info',
    start: new Date(start).toISOString(),
    end: new Date(start + 30_000).toISOString(),
    message: 'Event',
  };
}

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { 'content-type': 'application/json' } });

/** `GET events` as the server answers it: by the cameras asked for, newest id first. */
function page(events: readonly BoxEventModel[], query: URLSearchParams) {
  const cameras = query.getAll('camera');
  const before = query.get('before');
  const rows = events
    .filter(
      (one) =>
        (cameras.length === 0 || (one.cameraId !== null && cameras.includes(one.cameraId))) &&
        (before === null || one.id < before),
    )
    .sort((a, b) => (a.id < b.id ? 1 : -1));
  return { items: rows.slice(0, Number(query.get('limit') ?? '100')) };
}

function view(events: BoxEventModel[], props: Partial<TimeScrollerProps> = {}) {
  const asked: URLSearchParams[] = [];
  const sockets = fakeSockets();
  const box = createMockControlPlane(NOW);
  const onOpen = vi.fn();
  const fetch: Fetch = async (input, init) => {
    if (/\/events\?/.test(input)) {
      const query = new URL(input, 'http://x/').searchParams;
      if (query.get('limit') === String(DETECTION_PAGE)) asked.push(query);
      return json(page(events, query));
    }
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  const tree = (cameraIds: readonly string[], heldAt: number | null = null) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          deviceId="all-cameras"
          cameras={cameraIds.map((id) => ({ id, streams: ['main', 'sub'] as const }))}
          gridDetections={{ nameOf: (id) => NAMES[id] ?? id, onOpen }}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
          heldAt={heldAt}
          {...props}
        />
      </LiveSocketContext>
    </ApiContext>
  );
  const { rerender } = render(tree(['gate', 'yard']));
  /** The grid's cameras change (one added or taken away). */
  const showCameras = (cameraIds: readonly string[]) => {
    rerender(tree(cameraIds));
  };
  /** The grid is held at another moment (another day). */
  const holdAt = (atMs: number) => {
    rerender(tree(['gate', 'yard'], atMs));
  };
  /** An event on every socket the page holds open (the list's among them). */
  const tell = (one: BoxEventModel) => {
    act(() => {
      for (const socket of sockets.opened) {
        socket.open();
        socket.text({ type: 'event', event: one });
      }
    });
  };
  return { asked, onOpen, tell, showCameras, holdAt };
}

const menuKinds = async () => {
  await userEvent.click(await screen.findByRole('button', { name: 'Event marks' }));
  const camera = within(screen.getByRole('dialog', { name: 'Event marks' })).getByRole('group', {
    name: 'Camera',
  });
  const names = within(camera)
    .getAllByRole('checkbox')
    .map((box) => box.getAttribute('aria-label') ?? box.closest('label')?.textContent ?? '');
  await userEvent.keyboard('{Escape}');
  return names.join('|');
};

test("a camera added to the grid while Detections is open rereads the list, and the filter's list-only kinds start afresh", async () => {
  const { asked, showCameras } = view([
    event('e1', 'gate', 30, 'onvif_profile_m', 'cell_motion'),
    event('e2', 'yard', 20),
    event('e3', 'shed', 10),
  ]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  // The shed is added: the list is read again for the new set, with the shed's row.
  showCameras(['gate', 'yard', 'shed']);
  await waitFor(() => {
    expect(rows()).toHaveLength(3);
  });
  expect(asked.at(-1)?.getAll('camera').sort()).toEqual(['gate', 'shed', 'yard']);
  expect(asked.at(-1)?.get('before')).toBeNull();
  // The gate is taken away: its row goes, and its list-only kind leaves the filter.
  showCameras(['yard', 'shed']);
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
  expect(await menuKinds()).not.toContain('Cell motion');
});

test('the filter keeps a kind the list showed for those cameras', async () => {
  view([event('e1', 'gate', 30, 'onvif_profile_m', 'cell_motion'), event('e2', 'yard', 20)]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
  expect(await menuKinds()).toContain('Cell motion');
});

test("the filter keeps the kinds the list showed when another day is shown: the list is every day's", async () => {
  const { holdAt } = view([
    event('e1', 'gate', 30, 'onvif_profile_m', 'cell_motion'),
    event('e2', 'yard', 20),
  ]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
  expect(await menuKinds()).toContain('Cell motion');
  // The grid is held two days back: the list is the same one across days, so
  // the kind it showed stays.
  holdAt(NOW - 2 * 24 * 60 * MINUTE);
  expect(await menuKinds()).toContain('Cell motion');
});

const rows = () =>
  within(screen.getByRole('list', { name: 'Detections' })).getAllByTestId('detection-row');

async function openDetections() {
  await userEvent.click(await screen.findByRole('tab', { name: 'Detections' }));
}

test("the grid's Detections tab lists every shown camera's detections in one ask, newest first, each naming its camera", async () => {
  const { asked } = view([
    event('e1', 'gate', 30),
    event('e2', 'yard', 20),
    event('e3', 'shed', 15),
    event('e4', 'gate', 10),
  ]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(3);
  });
  expect(asked).toHaveLength(1);
  expect(asked[0]?.getAll('camera').sort()).toEqual(['gate', 'yard']);
  // The shed is not in the grid: it is not listed.
  expect(rows().map((row) => within(row).getByTestId('detection-camera').textContent)).toEqual([
    'Gate',
    'Yard',
    'Gate',
  ]);
  expect(rows()[0]).toHaveAccessibleName(/^Person, Gate, at /);
  // Each row's kind line leads with the kind's glyph.
  for (const row of rows()) expect(row.querySelector('[data-kind-icon="person"]')).not.toBeNull();
});

test("a new detection of a shown camera on the socket heads the grid's list at once, another camera's does not", async () => {
  const { asked, tell } = view([event('e1', 'gate', 30)]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(1);
  });
  tell(event('e9', 'yard', 1));
  tell(event('e8', 'shed', 1));
  expect(rows()).toHaveLength(2);
  expect(within(rows()[0] as HTMLElement).getByTestId('detection-camera')).toHaveTextContent(
    'Yard',
  );
  expect(asked).toHaveLength(1);
});

test("the grid's list shows Bullseye's detections as their own source and leaves out its plain motion", async () => {
  view([
    event('e1', 'gate', 30),
    event('e2', 'yard', 20, 'server_analytics', 'vehicle'),
    event('e3', 'gate', 10, 'server_motion', 'motion'),
  ]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  expect(rows()[0]).toHaveAccessibleName(/Bullseye detections\. Play$/);
  expect(screen.queryByRole('button', { name: /^Motion/ })).toBeNull();
});

test("the grid's list follows the timeline's kind filter, there even with the timeline's marks off", async () => {
  view([event('e1', 'gate', 30, 'onvif_profile_m', 'cell_motion'), event('e2', 'yard', 20)]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  // No grid marks are drawn (`gridMarks` not given): the filter is still there, for the list, and
  // holds a kind only the list has shown.
  await userEvent.click(screen.getByRole('tab', { name: 'Timeline' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Event marks' }));
  const camera = within(screen.getByRole('dialog', { name: 'Event marks' })).getByRole('group', {
    name: 'Camera',
  });
  await userEvent.click(within(camera).getByRole('checkbox', { name: 'Cell motion' }));
  await userEvent.keyboard('{Escape}');
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(1);
  });
  expect(rows()[0]).toHaveAccessibleName(/^Person, Yard, at /);
});

test("a row of the grid's list opens its camera at the event, less the lead-in", async () => {
  const { onOpen } = view([event('e1', 'gate', 30), event('e2', 'yard', 20)]);
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(2);
  });
  await userEvent.click(rows()[0] as HTMLElement);
  expect(onOpen).toHaveBeenCalledWith('yard', NOW - 20 * MINUTE - EVENT_LEAD_IN_MS);
});

test("the grid's tabs are on every standing column: only a phone and no list keep their heads", () => {
  view([]);
  expect(screen.getByRole('tab', { name: 'Detections' })).toBeInTheDocument();
  cleanup();
  for (const props of [{ phone: true }, { gridDetections: null }]) {
    view([], props);
    expect(screen.queryByRole('tab', { name: 'Detections' })).toBeNull();
    cleanup();
  }
});

test("one camera's list takes a new detection from the socket at once", async () => {
  const { tell } = view([event('e1', 'gate', 30)], {
    deviceId: 'gate',
    cameras: undefined,
    gridDetections: null,
    eventMarks: true,
    cameraName: 'Gate',
  });
  await openDetections();
  await waitFor(() => {
    expect(rows()).toHaveLength(1);
  });
  tell(event('e9', 'gate', 1, 'server_analytics', 'person'));
  expect(rows()).toHaveLength(2);
  expect(rows()[0]).toHaveAccessibleName(/^Person at .*Bullseye detections\. Play$/);
  expect(screen.queryByTestId('detection-camera')).toBeNull();
});
