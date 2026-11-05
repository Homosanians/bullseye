import { act, fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { StorageHealth, StreamEstimate } from '../../api/types';
import { StorageOverview } from './StorageOverview';

const GB = 1e9;
const format = (bytes: number) => `${String(Math.round(bytes / GB))} GB`;

function stream(cameraId: string, kind: 'main' | 'sub', usedGb: number): StreamEstimate {
  return {
    cameraId,
    stream: kind,
    budgetBytes: 100 * GB,
    usedBytes: usedGb * GB,
    bytesPerDay: GB,
    estimatedDays: 10,
    oldest: '2026-01-01T00:00:00Z',
    settled: false,
  };
}

const STORAGE: StorageHealth = {
  limitBytes: 1000 * GB,
  usedBytes: 65 * GB,
  filesystemBytes: 1500 * GB,
  reachDays: 20,
  totalDays: 30,
  limitedByFreeSpace: false,
  strategy: 'space',
  streams: [
    stream('gate', 'main', 30),
    stream('gate', 'sub', 10),
    stream('yard', 'main', 20),
    stream('yard', 'sub', 5),
  ],
  deletedCameras: [],
};

function renderOverview(storage: StorageHealth = STORAGE) {
  const box = createMockControlPlane();
  return render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <StorageOverview storage={storage} format={format} />
    </ApiContext>,
  );
}

const bar = () => screen.getByRole('button', { name: /^Recordings volume:/ });

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  vi.restoreAllMocks();
});

test('by quality is the default view: high quality, low quality and free, with the oldest recording', () => {
  renderOverview();

  expect(bar()).toHaveAccessibleName(
    'Recordings volume: High quality 50 GB, Low quality 15 GB, Free 935 GB',
  );
  expect(screen.getByRole('radio', { name: 'By quality' })).toBeChecked();
  expect(screen.getByText(/^Oldest recording: /)).toBeInTheDocument();
});

test('the toggle colours the bar by camera, with names and the high and low split', async () => {
  const user = userEvent.setup();
  renderOverview();

  await user.click(screen.getByRole('radio', { name: 'By camera' }));

  await vi.waitFor(() => {
    expect(bar().getAttribute('aria-label')).toContain(
      'Gate 40 GB (High quality 30 GB, low quality 10 GB)',
    );
  });
  expect(bar().getAttribute('aria-label')).toContain(
    'Yard 25 GB (High quality 20 GB, low quality 5 GB)',
  );
  expect(screen.getByText('Gate: 40 GB')).toBeInTheDocument();
});

test('a deleted camera whose footage is still there is named as it was and said to be deleted', async () => {
  const user = userEvent.setup();
  renderOverview({
    ...STORAGE,
    usedBytes: 72 * GB,
    streams: [...STORAGE.streams, stream('nvt-3', 'main', 7)],
    deletedCameras: [{ cameraId: 'nvt-3', name: 'Bakery', deletedAt: '2026-10-20T08:00:00Z' }],
  });

  await user.click(screen.getByRole('radio', { name: 'By camera' }));

  await vi.waitFor(() => {
    expect(bar().getAttribute('aria-label')).toContain('Bakery (deleted) 7 GB');
  });
  expect(bar().getAttribute('aria-label')).not.toContain('nvt-3');
});

test('the chosen view is remembered in this browser', async () => {
  const user = userEvent.setup();
  const { unmount } = renderOverview();
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  unmount();

  renderOverview();

  expect(screen.getByRole('radio', { name: 'By camera' })).toBeChecked();
});

test('a browser that refuses storage still shows the bar and the toggle', async () => {
  const user = userEvent.setup();
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  renderOverview();

  await user.click(screen.getByRole('radio', { name: 'By camera' }));

  expect(screen.getByRole('radio', { name: 'By camera' })).toBeChecked();
});

/** The bar's popover, once open. */
function popover(): HTMLElement {
  const box = document.getElementById(bar().getAttribute('aria-controls') ?? '');
  if (box === null) throw new Error('no popover');
  return box;
}

/** The rows of the popover's camera table: each row's cells' words. */
function hoverRows(): string[][] {
  return Array.from(popover().querySelectorAll('tbody tr')).map((row) =>
    Array.from(row.querySelectorAll('td')).map((cell) => cell.textContent),
  );
}

function hoverHeaders(): string[] {
  return Array.from(popover().querySelectorAll('thead th')).map((cell) => cell.textContent);
}

test('focusing the bar by keyboard shows a table of the cameras: swatch and camera, high and low quality', async () => {
  const user = userEvent.setup();
  renderOverview();
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  act(() => {
    bar().focus();
  });

  expect(bar()).toHaveAttribute('aria-expanded', 'true');
  await vi.waitFor(() => {
    expect(hoverRows()[0]).toEqual(['Gate', '30 GB', '10 GB']);
  });
  expect(hoverHeaders()).toEqual(['Camera', 'HQ', 'LQ']);
  expect(hoverRows()[1]).toEqual(['Yard', '20 GB', '5 GB']);
  expect(popover().querySelectorAll('tbody tr [data-swatch]')).toHaveLength(2);
  fireEvent.keyDown(bar(), { key: 'Escape' });
  expect(bar()).toHaveAttribute('aria-expanded', 'false');
});

test('by quality the popover still lists the groups', () => {
  renderOverview();
  act(() => {
    bar().focus();
  });

  expect(within(popover()).getByText('Free')).toBeInTheDocument();
  expect(popover().querySelector('table')).toBeNull();
});

const EVENTS: StorageHealth = {
  ...STORAGE,
  streams: [
    { ...stream('gate', 'main', 30), eventUsedBytes: 4 * GB },
    { ...stream('gate', 'sub', 10), eventUsedBytes: 1 * GB },
    stream('yard', 'main', 20),
    stream('yard', 'sub', 5),
  ],
};

test('the legend gives each camera its name and total only, whatever its event footage', async () => {
  const user = userEvent.setup();
  renderOverview(EVENTS);
  await user.click(screen.getByRole('radio', { name: 'By camera' }));

  await vi.waitFor(() => {
    expect(screen.getByText('Gate: 40 GB')).toBeInTheDocument();
  });
  expect(screen.getByText('Yard: 25 GB')).toBeInTheDocument();
  expect(screen.queryByText(/events \d/)).toBeNull();
});

test('the legend says what only cases keep, with no segment of its own: it is inside the cameras', () => {
  // "Cases only: 4.2 GB" in the bar's legend.
  const { unmount } = renderOverview({ ...STORAGE, lockedBytes: 7 * GB, casesOnlyBytes: 4 * GB });
  expect(screen.getByText('Cases only: 4 GB')).toBeInTheDocument();
  expect(bar()).not.toHaveAccessibleName(/Cases/);
  unmount();

  renderOverview({ ...STORAGE, lockedBytes: 7 * GB, casesOnlyBytes: null });
  expect(screen.queryByText(/Cases only/)).toBeNull();
});

test('the legend by quality gives each group its name and size', () => {
  renderOverview(EVENTS);

  expect(screen.getByText('High quality events: 4 GB')).toBeInTheDocument();
  expect(screen.getByText('Low quality events: 1 GB')).toBeInTheDocument();
});

test('the popover has event columns only when some camera keeps event footage, a dash where one keeps none', async () => {
  const user = userEvent.setup();
  renderOverview(EVENTS);
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  act(() => {
    bar().focus();
  });

  await vi.waitFor(() => {
    expect(hoverRows()[0]).toEqual(['Gate', '30 GB', '10 GB', '4 GB', '1 GB']);
  });
  expect(hoverHeaders()).toEqual(['Camera', 'HQ', 'LQ', 'Events HQ', 'Events LQ']);
  expect(hoverRows()[1]).toEqual(['Yard', '20 GB', '5 GB', '–', '–']);
});

function manyCameras(count: number): StorageHealth {
  const streams = Array.from({ length: count }, (_, index) =>
    stream(`cam-${String(index + 100)}`, 'main', index + 1),
  );
  return { ...STORAGE, usedBytes: 0, streams };
}

test('with many cameras the popover shows the largest that fit the screen and a line to the rest', async () => {
  const user = userEvent.setup();
  vi.spyOn(window, 'innerHeight', 'get').mockReturnValue(800);
  renderOverview(manyCameras(120));
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  act(() => {
    bar().focus();
  });

  const rows = hoverRows();
  expect(rows.length).toBeGreaterThan(3);
  expect(rows.length).toBeLessThan(20);
  // The largest first.
  expect(rows[0]?.[0]).toBe('cam-219');
  const more = await within(popover()).findByRole('button', {
    name: `and ${String(120 - rows.length)} more: see Storage per camera`,
  });
  expect(more).toBeInTheDocument();
});

test('a shorter screen shows fewer cameras', async () => {
  const user = userEvent.setup();
  const height = vi.spyOn(window, 'innerHeight', 'get').mockReturnValue(1000);
  const { unmount } = renderOverview(manyCameras(120));
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  act(() => {
    bar().focus();
  });
  const tall = hoverRows().length;
  unmount();

  height.mockReturnValue(500);
  renderOverview(manyCameras(120));
  act(() => {
    bar().focus();
  });

  expect(hoverRows().length).toBeLessThan(tall);
});

test('the line to the rest opens the per-camera section and goes to it', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  renderOverview(manyCameras(120));
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  act(() => {
    bar().focus();
  });

  await user.click(
    await within(popover()).findByRole('button', { name: /more: see Storage per camera$/ }),
  );

  // Not on this page: the retention page holds it, opened.
  expect(window.location.hash).toBe('#/settings/storage/retention');
  expect(window.localStorage.getItem('bullseye.storage-per-camera')).toBe('open');
});

test('without per-stream figures there is no toggle and one recordings segment', () => {
  renderOverview({ ...STORAGE, strategy: 'days', streams: [] });

  expect(screen.queryByRole('radio', { name: 'By camera' })).toBeNull();
  expect(bar()).toHaveAccessibleName('Recordings volume: Recordings 65 GB, Free 935 GB');
});
