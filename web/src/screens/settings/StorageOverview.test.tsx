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

test('focusing the bar by keyboard shows the breakdown, camera by camera', async () => {
  const user = userEvent.setup();
  renderOverview();
  await user.click(screen.getByRole('radio', { name: 'By camera' }));
  act(() => {
    bar().focus();
  });

  expect(bar()).toHaveAttribute('aria-expanded', 'true');
  const popover = document.getElementById(bar().getAttribute('aria-controls') ?? '');
  await vi.waitFor(() => {
    expect(popover).toHaveTextContent('High quality 30 GB, low quality 10 GB');
  });
  expect(within(popover as HTMLElement).getByText('Free')).toBeInTheDocument();
  fireEvent.keyDown(bar(), { key: 'Escape' });
  expect(bar()).toHaveAttribute('aria-expanded', 'false');
});

test('without per-stream figures there is no toggle and one recordings segment', () => {
  renderOverview({ ...STORAGE, strategy: 'days', streams: [] });

  expect(screen.queryByRole('radio', { name: 'By camera' })).toBeNull();
  expect(bar()).toHaveAccessibleName('Recordings volume: Recordings 65 GB, Free 935 GB');
});
