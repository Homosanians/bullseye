import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { App } from '../App';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { SystemMetrics } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { System } from './System';
import { UPTIME_TICK_MS } from './system/Hardware';

const NOW = Date.UTC(2026, 10, 1, 12, 0);

/** A window of this width, as far as the media queries on width go. */
function viewportWidth(width: number) {
  vi.stubGlobal('matchMedia', (query: string) => {
    const max = /max-width:\s*(\d+)px/.exec(query);
    const min = /min-width:\s*(\d+)px/.exec(query);
    return {
      matches: (max ? width <= Number(max[1]) : true) && (min ? width >= Number(min[1]) : true),
      media: query,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    };
  });
}

function mockClient(): ApiClient {
  return createApiClient({ fetch: createMockControlPlane(NOW).fetch });
}

/** The page over the mock box, with `api`'s calls in place of its own (the Health section reads the rest). */
function renderSystem(api: Partial<ApiClient> = {}) {
  return render(
    <ApiContext value={{ ...mockClient(), ...api }}>
      <System />
    </ApiContext>,
  );
}

/**
 * Tests load every screen's style sheet with plain class names, so Select's `.chevron` (no pointer
 * events) also lands on the Table's chevron here; a browser scopes the two apart.
 */
const clicker = () => userEvent.setup({ pointerEventsCheck: 0 });

/** The cameras table's row that holds this camera's name. */
async function cameraRow(name: string): Promise<HTMLElement> {
  const table = await screen.findByRole('table', { name: 'Cameras' });
  const cell = within(table).getByText(name);
  return cell.closest('tr') as HTMLElement;
}

beforeEach(() => {
  viewportWidth(1280);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

test("the System entry is in the rail's footer for everyone", () => {
  window.location.hash = '#/devices';
  const { unmount } = render(
    <ApiContext value={mockClient()}>
      <App />
    </ApiContext>,
  );
  const rail = screen.getByRole('navigation', { name: 'Main' });
  const names = within(rail)
    .getAllByRole('link')
    .map((link) => link.getAttribute('aria-label'));
  expect(names.slice(-3)).toEqual(['Settings', 'Logs', 'System']);
  expect(within(rail).getByRole('link', { name: 'System' })).toHaveAttribute('href', '#/system');
  unmount();

  const viewer = { ...ADMIN_ME, isAdmin: false };
  render(
    <ApiContext value={mockClient()}>
      <App session={{ state: 'signedIn', userName: 'Viewer', me: viewer, version: '0.0.0-dev' }} />
    </ApiContext>,
  );
  const railAgain = screen.getByRole('navigation', { name: 'Main' });
  // Everyone sees the Codecs table there.
  expect(within(railAgain).getByRole('link', { name: 'System' })).toHaveAttribute(
    'href',
    '#/system',
  );
});

test('a non-admin sees the Codecs table alone, and the figures are never asked', async () => {
  const getSystemMetrics = vi.fn();
  const getSystemCodecs = vi.fn(() =>
    Promise.resolve({
      codecs: [
        { codec: 'h264', records: true, boxDecodes: 'software' },
        { codec: 'av1', records: false, boxDecodes: null },
      ],
    }),
  );
  render(
    <ApiContext value={{ getSystemMetrics, getSystemCodecs } as unknown as ApiClient}>
      <AsAdmin me={{ ...ADMIN_ME, isAdmin: false }}>
        <System />
      </AsAdmin>
    </ApiContext>,
  );
  const table = await screen.findByRole('table', { name: 'Codecs' });
  expect(within(table).getByText('H.264')).toBeVisible();
  expect(within(table).getByText('Software')).toBeVisible();
  expect(screen.queryByRole('heading', { name: 'Server' })).not.toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Acceleration' })).not.toBeInTheDocument();
  expect(getSystemMetrics).not.toHaveBeenCalled();
});

test("the verdicts read the server's sentences", async () => {
  renderSystem();
  const recording = await screen.findByRole('region', { name: 'Recording' });
  expect(within(recording).getByText('1 camera dropped frames: disk too slow')).toBeInTheDocument();
  expect(
    within(recording).getByText('Work waited for the disk 34% of the last 10 minutes.'),
  ).toBeInTheDocument();
  const detection = screen.getByRole('region', { name: 'Detection' });
  expect(
    within(detection).getByText('Detector is at capacity: 1 camera skips frames'),
  ).toBeInTheDocument();
  expect(within(detection).getByRole('link', { name: 'Intelligence settings' })).toHaveAttribute(
    'href',
    '#/settings/intelligence',
  );
});

test("Show the cameras filters the table to the verdict's cameras, and the filter clears", async () => {
  const user = userEvent.setup();
  renderSystem();
  const detection = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(detection).getByRole('button', { name: 'Show the cameras' }));

  const table = screen.getByRole('table', { name: 'Cameras' });
  expect(within(table).getByText('Yard')).toBeInTheDocument();
  expect(within(table).queryByText('Gantry')).not.toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Remove Detection: 1 camera' }));
  expect(within(table).getByText('Gantry')).toBeInTheDocument();
});

test('a camera without detection shows off', async () => {
  renderSystem();
  const hallway = await cameraRow('Hallway');
  expect(within(hallway).getAllByText('off').length).toBeGreaterThan(0);
  const yard = await cameraRow('Yard');
  expect(within(yard).queryByText('off')).not.toBeInTheDocument();
  // A loss cell: a dot, the share and the cause, on one line.
  const gantry = await cameraRow('Gantry');
  expect(within(gantry).getByText('6.5%')).toBeInTheDocument();
  expect(within(gantry).getByText('disk too slow')).toBeInTheDocument();
});

test('opening a camera shows its two flow paths', async () => {
  const user = clicker();
  renderSystem();
  await cameraRow('Yard');
  await user.click(screen.getByRole('button', { name: 'Show details for Yard' }));

  expect(screen.getByRole('list', { name: 'Recording path' })).toBeInTheDocument();
  expect(screen.getByRole('list', { name: 'Detection path' })).toBeInTheDocument();
});

test('the GPU reads Not measured yet while the box does not report it', async () => {
  renderSystem();
  const acceleration = await screen.findByRole('region', { name: 'Acceleration' });
  const term = within(acceleration).getByText('GPU for detection');
  expect(term.nextElementSibling?.textContent).toBe('Not measured yet');
  const gpu = within(acceleration).getByText('GPU busy');
  expect(gpu.nextElementSibling?.textContent).toBe('Not measured yet');
});

test('the Acceleration card shows the decode path and box codecs', async () => {
  renderSystem();
  const acceleration = await screen.findByRole('region', { name: 'Acceleration' });
  const decoding = within(acceleration).getByText('Decoding');
  expect(decoding.nextElementSibling?.textContent).toBe(
    'Hardware (VA-API) on 5 cameras, software on 1',
  );

  const codecs = screen.getByRole('table', { name: 'Codecs' });
  const boxDecodes = within(codecs)
    .getAllByRole('row')
    .slice(1)
    .map((row) => row.querySelectorAll('td')[2]?.textContent);
  expect(boxDecodes).toEqual(['Hardware', 'Hardware', 'Software']);
});

test('detection off everywhere leaves the detector chart Not measured yet', async () => {
  const whole = await mockClient().getSystemMetrics('1h');
  const off: SystemMetrics = {
    ...whole,
    detection: { state: 'ok', sentence: 'Detection is off', evidence: null, cameraIds: [] },
    cameras: whole.cameras.map((camera) => ({
      ...camera,
      detecting: false,
      decodedFps: null,
      analysedFps: null,
      detectMs: null,
      decodeMs: null,
      skippedPercent: null,
    })),
    series: whole.series
      .filter((s) => !/^cam\.[^.]+\.(decoded|analysed|skipped)$/.test(s.key))
      .map((s) =>
        s.key.startsWith('detector.') || s.key === 'lost.skipped'
          ? { ...s, values: s.values.map(() => null) }
          : s,
      ),
  };
  const getSystemMetrics = vi.fn().mockResolvedValue(off);
  renderSystem({ getSystemMetrics });

  // The verdict, the chart and the table say the same thing.
  const verdict = await screen.findByRole('region', { name: 'Detection' });
  expect(within(verdict).getByText('Detection is off')).toBeInTheDocument();
  expect(
    within(verdict).queryByRole('button', { name: 'Show the cameras' }),
  ).not.toBeInTheDocument();
  const detector = await screen.findByRole('region', { name: 'Detector' });
  // The chart stays, its figures and its series say they are not measured.
  expect(within(detector).getByRole('img', { name: 'Detector' })).toBeInTheDocument();
  expect(within(detector).getAllByText('Not measured yet').length).toBeGreaterThan(0);
  expect(within(detector).getByText('a frame').nextElementSibling?.textContent).toBe(
    'Not measured yet',
  );
  expect(within(detector).getByText('fps analysed').nextElementSibling?.textContent).toBe(
    'Not measured yet',
  );
  const hallway = await cameraRow('Yard');
  expect(within(hallway).getAllByText('off').length).toBeGreaterThan(0);
});

test('no rendered text uses an arrow or a middle dot as a separator', async () => {
  const user = clicker();
  renderSystem();
  await cameraRow('Gantry');
  await user.click(screen.getByRole('button', { name: 'Show details for Gantry' }));
  expect(document.body.textContent).not.toMatch(/[→·▸▾●]/);
});

test('on a phone the cameras are cards that open onto their flow paths', async () => {
  viewportWidth(390);
  const user = userEvent.setup();
  renderSystem();
  const cameras = await screen.findByRole('region', { name: 'Cameras' });
  expect(within(cameras).queryByRole('table')).not.toBeInTheDocument();
  const yard = within(cameras).getByRole('button', { name: /Yard/ });
  expect(yard).toHaveAttribute('aria-expanded', 'false');
  await user.click(yard);
  expect(yard).toHaveAttribute('aria-expanded', 'true');
  expect(screen.getByRole('list', { name: 'Detection path' })).toBeInTheDocument();
});

test('a verdict whose cameras are gone now says so, and the filter clears', async () => {
  const whole = await mockClient().getSystemMetrics('1h');
  const gone: SystemMetrics = {
    ...whole,
    detection: { ...whole.detection, cameraIds: ['removed-camera'] },
  };
  const user = userEvent.setup();
  renderSystem({ getSystemMetrics: vi.fn().mockResolvedValue(gone) });
  const detection = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(detection).getByRole('button', { name: 'Show the cameras' }));

  const table = screen.getByRole('table', { name: 'Cameras' });
  expect(within(table).getByText('No camera matches this verdict now')).toBeInTheDocument();
  await user.click(within(table).getByRole('button', { name: 'Show every camera' }));
  expect(within(table).getByText('Gantry')).toBeInTheDocument();
});

test('on a tablet the reordered columns have no group headers', async () => {
  viewportWidth(768);
  renderSystem();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  expect(within(table).queryByRole('columnheader', { name: 'Recording' })).not.toBeInTheDocument();
  // A header's text may run on into its (i) tip's words: each starts with its name.
  const heads = within(table)
    .getAllByRole('columnheader')
    .map((head) => head.textContent);
  const order = ['Camera', 'Received', 'Lost', 'Analysed', 'Skipped', 'In', 'Written', 'Decoded'];
  expect(heads).toHaveLength(order.length + 1);
  order.forEach((name, i) => {
    expect(heads[i]?.startsWith(name)).toBe(true);
  });
});

test('on a phone a verdict whose cameras are gone says so, and the filter clears', async () => {
  viewportWidth(390);
  const whole = await mockClient().getSystemMetrics('1h');
  const gone: SystemMetrics = {
    ...whole,
    detection: { ...whole.detection, cameraIds: ['removed-camera'] },
  };
  const user = userEvent.setup();
  renderSystem({ getSystemMetrics: vi.fn().mockResolvedValue(gone) });
  const detection = await screen.findByRole('region', { name: 'Detection' });
  await user.click(within(detection).getByRole('button', { name: 'Show the cameras' }));

  const cameras = screen.getByRole('region', { name: 'Cameras' });
  expect(within(cameras).getByText('No camera matches this verdict now')).toBeInTheDocument();
  expect(within(cameras).queryByRole('button', { name: /Gantry/ })).not.toBeInTheDocument();
  await user.click(within(cameras).getByRole('button', { name: 'Show every camera' }));
  expect(within(cameras).getByRole('button', { name: /Gantry/ })).toBeInTheDocument();
});

test('Up for moves on by itself while the polls bring nothing new', async () => {
  // The mock answers on a timer of its own: it is asked before the clock is faked.
  const whole = await mockClient().getSystemMetrics('1h');
  vi.useFakeTimers({
    toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'],
  });
  vi.setSystemTime(NOW);
  const first: SystemMetrics = {
    ...whole,
    nowUnixMs: NOW,
    hardware: { ...whole.hardware, upSinceUnixMs: NOW - 2 * 3_600_000 + 30_000 },
  };
  // Every later poll: the same figures and no newer point.
  const getSystemMetrics = vi
    .fn()
    .mockResolvedValueOnce(first)
    .mockResolvedValue({ ...first, series: [] });
  renderSystem({ getSystemMetrics });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  const box = screen.getByRole('region', { name: 'Server' });
  expect(within(box).getByText('Up for').nextElementSibling?.textContent).toBe('1 hour');

  await act(async () => {
    await vi.advanceTimersByTimeAsync(UPTIME_TICK_MS);
  });
  expect(getSystemMetrics.mock.calls.length).toBeGreaterThan(1);
  expect(within(box).getByText('Up for').nextElementSibling?.textContent).toBe('2 hours');
});

test('a camera the AI host or the media core has not reported reads Not measured yet, never 0', async () => {
  renderSystem();
  const sideGate = await cameraRow('Side gate');
  // Decoded, Analysed, Detect and Skipped.
  expect(within(sideGate).getAllByText('Not measured yet')).toHaveLength(4);
  expect(within(sideGate).queryByText('off')).not.toBeInTheDocument();
  const backGarden = await cameraRow('Back garden');
  // In, Received, Written and Lost.
  expect(within(backGarden).getAllByText('Not measured yet')).toHaveLength(4);
});

test('while the first answer is on its way the page says neither Live nor Not updating', async () => {
  let fail: (reason: unknown) => void = () => undefined;
  const getSystemMetrics = vi.fn(
    () =>
      new Promise<SystemMetrics>((_resolve, reject) => {
        fail = reject;
      }),
  );
  renderSystem({ getSystemMetrics });
  expect(screen.queryByText('Not updating')).not.toBeInTheDocument();
  expect(screen.queryByText('Live')).not.toBeInTheDocument();
  await act(async () => {
    fail(new Error('offline'));
    await Promise.resolve();
  });
  expect(await screen.findByText('Not updating')).toBeInTheDocument();
});

test('the Server card links to the source of the running commit, under the version', async () => {
  const mock = mockClient();
  renderSystem({
    getSystemMetrics: async (range, since) => ({
      ...(await mock.getSystemMetrics(range, since)),
      version: '0.0.0-lan+cafe1234',
    }),
  });

  const server = await screen.findByRole('region', { name: 'Server' });
  expect(within(server).getByRole('link', { name: 'Source code' })).toHaveAttribute(
    'href',
    'https://github.com/Homosanians/bullseye/tree/cafe1234',
  );
  expect(within(server).getByText('Licensed under AGPL-3.0-or-later')).toBeInTheDocument();
});
