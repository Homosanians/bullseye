import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { Device } from '../api/types';
import {
  cameraStates,
  formatAge,
  formatBytes,
  oldestStart,
  resolutionCounts,
  stateHrefs,
  storageLine,
} from './dashboardFacts';
import titleCount from '../components/TitleCount.module.css';
import { cssClass } from '../test/cssClass';
import { coverageServed } from './coverageServed';
import { CARDS_STORAGE_KEY, SystemCards } from './SystemCards';

/*
 * The live dashboard's system cards: each is drawn only when the box answers what it shows.
 * The mocked box answers everything it serves; the stand-ins below take one answer away.
 */

const HOUR = 3_600_000;
const NOW = Date.parse('2026-10-15T12:00:00Z');

afterEach(() => {
  vi.restoreAllMocks();
  window.localStorage.clear();
});

/** The mocked box, with some routes answered otherwise. */
function boxWith(overrides: Record<string, () => Response | Promise<Response>> = {}): Fetch {
  const box = createMockControlPlane(NOW).fetch;
  return (input, init) => {
    const route = /api\/v1\/([^?]*)/.exec(input)?.[1] ?? '';
    for (const [pattern, answer] of Object.entries(overrides)) {
      if (new RegExp(`^${pattern}$`).test(route)) return Promise.resolve(answer());
    }
    return box(input, init);
  };
}

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });
const routeMissing = () =>
  json(404, { type: 'about:blank', title: 'The API route was not found', status: 404 });

async function renderCards(fetch: Fetch, api = createApiClient({ fetch })) {
  const devices: Device[] = await api.listDevices();
  render(
    <ApiContext value={api}>
      <SystemCards devices={devices} />
    </ApiContext>,
  );
  return screen.getByRole('complementary', { name: 'System status' });
}

test('with everything served: the clock, storage, the oldest recording, cameras by state and by resolution', async () => {
  const cards = await renderCards(boxWith());

  const storage = await within(cards).findByRole('link', { name: /Recordings use/ });
  expect(storage).toHaveAttribute('href', '#/settings/storage');
  // Of the space limit, not of the disk: the limit is 90 % of the volume by default.
  expect(storage).toHaveTextContent('1.20 TB of 3.60 TB limit');
  expect(storage).toHaveAccessibleName(
    'Storage working. Recordings use 1.20 TB of the 3.60 TB space limit. Storage settings',
  );
  expect(await within(cards).findByText('Oldest recording')).toBeInTheDocument();
  expect(within(cards).getByText(/^\d+d \d+h$/)).toBeInTheDocument();

  const states = within(cards)
    .getAllByRole('link')
    .filter((link) => link !== storage);
  expect(states.map((link) => [link.textContent, link.getAttribute('href')])).toEqual([
    ['8Online', '#/devices?status=online'],
    ['1Connecting', '#/devices?status=connecting'],
    ['1Unreachable', '#/devices?status=unreachable'],
    // Cellar is connecting and has never dropped, so no alert; the states add up to the ten cameras.
    ['0Needs attention', '#/devices?status=needs-attention'],
    ['0With warnings', '#/devices?alerts=with'],
  ]);
  const chips = within(cards).getByRole('list', { name: 'By resolution' });
  expect(
    within(chips)
      .getAllByRole('listitem')
      .map((chip) => chip.textContent),
  ).toEqual(['8MP×10: 10']);
  // There is no software version to show: the box does not serve one.
  expect(within(cards).queryByText(/version/i)).not.toBeInTheDocument();
});

test('a health report that fails, or has no storage, draws no storage card', async () => {
  const failing = await renderCards(
    boxWith({ health: () => json(503, { status: 503, title: 'Down' }) }),
  );
  await within(failing).findByRole('heading', { name: 'Cameras 10' });
  await new Promise((resolve) => setTimeout(resolve, 20));
  expect(within(failing).queryByRole('link', { name: /Recordings use/ })).not.toBeInTheDocument();
});

test('a health report without storage draws no storage card', async () => {
  const cards = await renderCards(
    boxWith({ health: () => json(200, { status: 'ok', alerts: [], storage: null }) }),
  );
  await waitFor(() => {
    expect(within(cards).getByRole('heading', { name: 'Cameras 10' })).toBeInTheDocument();
  });
  // The count is the shared part's, after the title: never in brackets (proposal C).
  expect(within(cards).queryByText(/\(10\)/)).not.toBeInTheDocument();
  expect(
    within(cards).getByText('10', { selector: `.${cssClass(titleCount, 'count')}` }),
  ).toBeInTheDocument();
  await new Promise((resolve) => setTimeout(resolve, 20));
  expect(within(cards).queryByRole('link', { name: /Recordings use/ })).not.toBeInTheDocument();
});

test('a storage alert turns the storage mark to a warning', async () => {
  const cards = await renderCards(
    boxWith({
      health: () =>
        json(200, {
          status: 'warning',
          alerts: [
            {
              kind: 'disk-too-slow',
              severity: 'warning',
              message: 'The disk is too slow.',
              cameraId: null,
              since: new Date(NOW).toISOString(),
            },
          ],
          storage: {
            limitBytes: 3.6e12,
            usedBytes: 1.2e12,
            filesystemBytes: 4e12,
            reachDays: 41,
            totalDays: 30,
            limitedByFreeSpace: false,
            strategy: 'days',
            streams: [],
            deletedCameras: [],
          },
        }),
    }),
  );
  expect(
    await within(cards).findByRole('link', { name: /^Storage needs attention\. / }),
  ).toBeInTheDocument();
});

test('an info alert about the recording history does not turn the storage card to a warning', async () => {
  const cards = await renderCards(
    boxWith({
      health: () =>
        json(200, {
          status: 'ok',
          alerts: [
            {
              kind: 'retention-short-history',
              severity: 'info',
              message: 'The low quality history is under a day.',
              cameraId: 'gate',
              since: new Date(NOW).toISOString(),
            },
          ],
          storage: {
            limitBytes: 3.6e12,
            usedBytes: 1.2e12,
            filesystemBytes: 4e12,
            reachDays: 41,
            totalDays: 30,
            limitedByFreeSpace: false,
            strategy: 'space',
            streams: [],
            deletedCameras: [],
          },
        }),
    }),
  );

  expect(
    await within(cards).findByRole('link', { name: /^Storage working\. / }),
  ).toBeInTheDocument();
});

test('a limit capped by free space is labelled on the storage card', async () => {
  const cards = await renderCards(
    boxWith({
      health: () =>
        json(200, {
          status: 'ok',
          alerts: [],
          storage: {
            limitBytes: 2.5e12,
            usedBytes: 1.2e12,
            filesystemBytes: 2.5e12,
            reachDays: 41,
            totalDays: 30,
            limitedByFreeSpace: true,
            strategy: 'days',
            streams: [],
            deletedCameras: [],
          },
        }),
    }),
  );
  const link = await within(cards).findByRole('link', {
    name: /^Storage working\. Recordings use 1\.20 TB of the 2\.50 TB space limit, limited by free space\./,
  });
  expect(link).toHaveTextContent('1.20 TB of 2.50 TB limit (limited by free space)');
});

test('the cameras the health report has an alert about need attention, and lead to their filter', async () => {
  const alert = (cameraId: string, kind: string) => ({
    kind,
    severity: 'error',
    message: 'Something is wrong with this camera.',
    cameraId,
    since: new Date(NOW).toISOString(),
  });
  const health = (alerts: unknown[]) => () =>
    json(200, {
      status: 'error',
      alerts,
      storage: null,
    });
  const login = await renderCards(
    boxWith({
      health: health([
        alert('workshop', 'camera-needs-login'),
        alert('yard', 'camera-needs-login'),
      ]),
    }),
  );
  expect(await within(login).findByRole('link', { name: '2 With warnings' })).toHaveAttribute(
    'href',
    '#/devices?alerts=with',
  );
  cleanup();

  // A login and a refused camera lead to the same filter: the alerts are one source.
  const mixed = await renderCards(
    boxWith({
      health: health([alert('workshop', 'camera-needs-login'), alert('yard', 'camera-refused')]),
    }),
  );
  expect(await within(mixed).findByRole('link', { name: '2 With warnings' })).toHaveAttribute(
    'href',
    '#/devices?alerts=with',
  );
});

test('an info alert about a camera is not counted as an alert, a warning is', async () => {
  const health = (severity: string) => () =>
    json(200, {
      status: 'ok',
      alerts: [
        {
          kind: 'camera-clock-rate-corrected',
          severity,
          message: 'The camera clock was corrected.',
          cameraId: 'workshop',
          since: new Date(NOW).toISOString(),
        },
      ],
      storage: null,
    });
  const info = await renderCards(boxWith({ health: health('info') }));
  expect(await within(info).findByRole('link', { name: '0 With warnings' })).toBeInTheDocument();
  cleanup();
  const warning = await renderCards(boxWith({ health: health('warning') }));
  expect(await within(warning).findByRole('link', { name: '1 With warnings' })).toBeInTheDocument();
});

test('the oldest recording is one footage extent per camera, and no coverage', async () => {
  const extent = vi.fn();
  const coverage = vi.fn();
  const box = createMockControlPlane(NOW).fetch;
  const fetch: Fetch = (input, init) => {
    if (input.includes('/footage/extent')) extent(input);
    if (input.includes('/coverage')) coverage(input);
    return box(input, init);
  };
  const cards = await renderCards(fetch);
  expect(await within(cards).findByText('Oldest recording')).toBeInTheDocument();
  expect(within(cards).getByText(/^\d+d \d+h$/)).toBeInTheDocument();
  expect(extent).toHaveBeenCalledTimes(10);
  expect(new Set(extent.mock.calls.map(([url]) => String(url))).size).toBe(10);
  expect(coverage).not.toHaveBeenCalled();
});

test('a 404 for one camera leaves coverage on for the others', async () => {
  const fetch = boxWith({
    'devices/yard/footage/extent': () =>
      json(404, { type: 'about:blank', title: 'The device was not found', status: 404 }),
  });
  const api = createApiClient({ fetch });
  const cards = await renderCards(fetch, api);
  expect(await within(cards).findByText('Oldest recording')).toBeInTheDocument();
  expect(coverageServed(api)).toBe(true);
});

test('a box that does not serve coverage draws no oldest recording, and is not asked again', async () => {
  const coverage = vi.fn(routeMissing);
  const fetch = boxWith({ 'devices/[^/]+/footage/extent': coverage });
  const api = createApiClient({ fetch });
  const cards = await renderCards(fetch, api);
  await within(cards).findByRole('link', { name: /Recordings use/ });
  await waitFor(() => {
    expect(coverage).toHaveBeenCalledTimes(10);
  });
  expect(within(cards).queryByText('Oldest recording')).not.toBeInTheDocument();

  // Shown again (the way back from the one-camera view): the box is not asked again.
  cleanup();
  const again = await renderCards(fetch, api);
  await within(again).findByRole('link', { name: /Recordings use/ });
  await new Promise((resolve) => setTimeout(resolve, 20));
  expect(coverage).toHaveBeenCalledTimes(10);
});

test('no cameras: no camera cards, the clock and storage still', async () => {
  const cards = await renderCards(boxWith({ devices: () => json(200, { items: [] }) }));
  await within(cards).findByRole('link', { name: /Recordings use/ });
  expect(within(cards).queryByText(/^Cameras/)).not.toBeInTheDocument();
  expect(within(cards).queryByText('Oldest recording')).not.toBeInTheDocument();
});

test('folding the column is remembered in this browser, and a browser that keeps nothing still folds', async () => {
  const user = userEvent.setup();
  await renderCards(boxWith());
  const fold = screen.getByRole('button', { name: 'Hide system status', expanded: true });
  await user.click(fold);
  expect(screen.getByRole('button', { name: 'Show system status', expanded: false })).toBe(fold);
  expect(window.localStorage.getItem(CARDS_STORAGE_KEY)).toBe('folded');

  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  cleanup();
  await renderCards(boxWith());
  const open = screen.getByRole('button', { name: 'Hide system status', expanded: true });
  await user.click(open);
  expect(open).toHaveAttribute('aria-expanded', 'false');
});

// ---------- The rules, apart from the screen ----------

const camera = (status: Device['status'], height: number | null): Device => ({
  id: `${status}-${String(height)}`,
  kind: 'camera',
  name: 'Camera',
  status,
  model: 'Model',
  address: '192.0.2.10',
  linkQuality: null,
  lastEventAt: null,
  recordingMode: 'always',
  streams: [
    {
      role: 'main',
      state: 'receiving',
      codec: null,
      width: height === null ? null : Math.round((height * 16) / 9),
      height,
      frameRate: null,
      gopSeconds: null,
      bitrateKbps: null,
    },
  ],
});

test('the states add up to the number of cameras, whatever the mix', () => {
  const mixes: string[][] = [
    ['online', 'online', 'online', 'online', 'online', 'online', 'connecting'],
    ['online', 'unreachable', 'needs-attention', 'disabled', 'unknown', 'connecting', 'online'],
    ['asleep', 'online', 'asleep'],
    [],
  ];
  for (const statuses of mixes) {
    const devices = statuses.map((status) => camera(status, 1080));
    const { alerts, ...states } = cameraStates(devices, null);
    expect(alerts).toBe(0);
    expect(Object.values(states).reduce((sum, count) => sum + count, 0)).toBe(devices.length);
  }
});

test('seven cameras, one of them dropped: the card counts seven and the alert names the dropped one', async () => {
  const devices = [
    ...Array.from({ length: 6 }, (_, index) => ({ ...camera('online', 1080), id: `ok-${index}` })),
    { ...camera('connecting', 1080), id: 'drive', name: 'Dune' },
  ];
  const cards = await renderCards(
    boxWith({
      devices: () => json(200, { items: devices }),
      health: () =>
        json(200, {
          status: 'warning',
          storage: null,
          alerts: [
            {
              kind: 'camera-reconnecting',
              severity: 'warning',
              message: 'Dune stopped sending video.',
              cameraId: 'drive',
              since: new Date(NOW).toISOString(),
            },
          ],
        }),
    }),
  );
  const section = await within(cards).findByRole('region', { name: 'Cameras 7' });
  expect(within(section).getByRole('link', { name: '6 Online' })).toBeVisible();
  expect(within(section).getByRole('link', { name: '1 Connecting' })).toBeVisible();
  expect(within(section).getByRole('link', { name: '1 With warnings' })).toBeVisible();
});

test('cameras by state, and by the class of their main stream', () => {
  const devices = [
    camera('online', 2160),
    camera('online', 3000),
    camera('unreachable', 1080),
    camera('connecting', null),
    camera('online', 480),
  ];
  // Connecting is no state that needs anyone; an alert about a camera is.
  expect(cameraStates(devices, null)).toEqual({
    online: 3,
    connecting: 1,
    unreachable: 1,
    needsAttention: 0,
    disabled: 0,
    unknown: 0,
    alerts: 0,
  });
  const health = {
    status: 'error' as const,
    storage: null,
    alerts: [
      {
        kind: 'camera-refused',
        severity: 'error' as const,
        message: 'Refused.',
        cameraId: 'unreachable-1080',
        since: new Date(NOW).toISOString(),
      },
    ],
  };
  expect(cameraStates(devices, health)).toEqual({
    online: 3,
    connecting: 1,
    unreachable: 1,
    needsAttention: 0,
    disabled: 0,
    unknown: 0,
    alerts: 1,
  });
  // The alerts always lead to the list filtered to them, whatever kind the alerts are.
  expect(stateHrefs().alerts).toBe('#/devices?alerts=with');
  expect(stateHrefs().online).toBe('#/devices?status=online');
  // Unreachable and needs-attention are counted apart, never as one.
  const mixed = [
    camera('unreachable', 1080),
    camera('needs-attention', 1080),
    camera('needs-attention', 1080),
  ];
  expect(cameraStates(mixed, null)).toEqual({
    online: 0,
    connecting: 0,
    unreachable: 1,
    needsAttention: 2,
    disabled: 0,
    unknown: 0,
    alerts: 0,
  });
  expect(resolutionCounts(devices)).toEqual({
    // Only the sizes the box has, smallest first: 853×480, 1920×1080, 3840×2160, 5333×3000.
    classes: [
      { name: '0.4MP', count: 1 },
      { name: '2MP', count: 1 },
      { name: '8MP', count: 1 },
      { name: '16MP', count: 1 },
    ],
    unknown: 1,
  });
});

test('ages, sizes and the storage line', () => {
  expect(formatAge((14 * 24 + 1) * HOUR + 19 * 60_000)).toBe('14d 1h');
  expect(formatAge(5 * HOUR + 12 * 60_000)).toBe('5h 12m');
  expect(formatAge(12 * 60_000 + 5000)).toBe('12m');
  expect(formatAge(30_000)).toBe('Under a minute');
  expect(formatBytes(1.2e12)).toBe('1.20 TB');
  expect(formatBytes(950e9)).toBe('950 GB');
  expect(formatBytes(12.34e9)).toBe('12.3 GB');
  const limits = {
    limitBytes: 1e12,
    filesystemBytes: 2e12,
    reachDays: 10,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'days' as const,
    streams: [],
    deletedCameras: [],
  };
  expect(storageLine({ ...limits, usedBytes: 0.5e12 }, false).tone).toBe('success');
  // A full limit is the recorder's normal state: it deletes the oldest footage there.
  expect(storageLine({ ...limits, usedBytes: 0.99e12 }, false).tone).toBe('success');
  expect(storageLine({ ...limits, usedBytes: 0.1e12 }, true).tone).toBe('warning');
  // A limit capped at what the disk holds is labelled so, and is no warning on its own.
  expect(
    storageLine({ ...limits, usedBytes: 0.5e12, limitedByFreeSpace: true }, false),
  ).toMatchObject({ capped: true, tone: 'success' });
  expect(
    oldestStart([
      { streams: [{ role: 'main', start: '2026-10-10T00:00:00Z', end: '2026-10-11T00:00:00Z' }] },
      { streams: [{ role: 'sub', start: '2026-10-01T00:00:00Z', end: '2026-10-02T00:00:00Z' }] },
    ]),
  ).toBe(Date.parse('2026-10-01T00:00:00Z'));
  expect(oldestStart([{ streams: [] }])).toBeNull();
});

test('a state with no camera in it takes no state colour: a zero needs no attention', async () => {
  const cards = await renderCards(boxWith());
  await within(cards).findByRole('link', { name: /Recordings use/ });

  const state = (name: string) => within(cards).getByRole('link', { name });
  // The colour hangs on data-state (screens.module.css); a zero has none, so it is plain text.
  expect(state('8 Online')).toHaveAttribute('data-state', 'online');
  expect(state('1 Unreachable')).toHaveAttribute('data-state', 'unreachable');
  expect(state('0 Needs attention')).not.toHaveAttribute('data-state');
  expect(state('0 With warnings')).not.toHaveAttribute('data-state');
});
