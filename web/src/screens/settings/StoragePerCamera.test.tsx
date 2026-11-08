import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { StorageHealth, StreamEstimate } from '../../api/types';
import { goToPerCamera, StoragePerCamera } from './StoragePerCamera';

const GB = 1e9;
const DAY_MS = 86_400_000;
const NOW = Date.parse('2026-11-03T12:00:00Z');

function stream(
  cameraId: string,
  kind: 'main' | 'sub',
  usedGb: number,
  extra: Partial<StreamEstimate> = {},
): StreamEstimate {
  return {
    cameraId,
    stream: kind,
    budgetBytes: 100 * GB,
    usedBytes: usedGb * GB,
    bytesPerDay: GB,
    estimatedDays: 10,
    oldest: new Date(NOW - 5 * DAY_MS).toISOString(),
    settled: false,
    ...extra,
  };
}

const STORAGE: StorageHealth = {
  limitBytes: 1000 * GB,
  usedBytes: 72 * GB,
  filesystemBytes: 1500 * GB,
  reachDays: 20,
  totalDays: 30,
  limitedByFreeSpace: false,
  strategy: 'space',
  streams: [
    stream('gate', 'main', 30),
    stream('gate', 'sub', 10, { estimatedDays: null }),
    stream('yard', 'main', 20, { settled: true }),
    stream('nvt-3', 'main', 7),
  ],
  deletedCameras: [{ cameraId: 'nvt-3', name: 'Bakery', deletedAt: '2026-10-20T08:00:00Z' }],
};

function renderSection(storage: StorageHealth = STORAGE) {
  const box = createMockControlPlane();
  return render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <StoragePerCamera storage={storage} now={NOW} />
    </ApiContext>,
  );
}

const toggle = () => screen.getByRole('button', { name: 'Storage per camera' });
const table = () => screen.getByRole('table', { name: 'Storage per camera' });

function cells(name: RegExp): string[] {
  const row = within(table()).getByRole('cell', { name }).closest('tr');
  if (row === null) throw new Error('no row');
  return within(row)
    .getAllByRole('cell')
    .map((cell) => cell.textContent);
}

function names(): string[] {
  return within(table())
    .getAllByRole('row')
    .slice(1)
    .map((row) => within(row).getAllByRole('cell')[0]?.textContent ?? '');
}

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  vi.restoreAllMocks();
});

test('the section is collapsed by default, and opening it is remembered', async () => {
  const user = userEvent.setup();
  const { unmount } = renderSection();

  expect(toggle()).toHaveAttribute('aria-expanded', 'false');
  expect(screen.queryByRole('table')).toBeNull();

  await user.click(toggle());
  expect(table()).toBeInTheDocument();
  unmount();

  renderSection();
  expect(toggle()).toHaveAttribute('aria-expanded', 'true');
  expect(table()).toBeInTheDocument();
});

test('each camera has its sizes with how long they last, and its oldest footage; the old states carry over', async () => {
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());

  expect(
    within(table())
      .getAllByRole('columnheader')
      .map((header) => header.textContent),
  ).toEqual(['Camera', 'High quality', 'Low quality', 'Oldest footage']);
  await within(table()).findByRole('cell', { name: /^Gate/ });
  const gate = cells(/^Gate/);
  expect(gate[1]).toBe('30.0 GB, ≈ 10 days');
  expect(gate[2]).toBe('10.0 GB, not estimated yet');
  expect(gate[3]).toMatch(/2026/);
  expect(cells(/^Yard/).slice(1, 3)).toEqual(['20.0 GB, not recording', '–']);
});

/** A cell's visible lines: the size first, then its second fact. */
function lines(name: RegExp, column: number): string[] {
  const row = within(table()).getByRole('cell', { name }).closest('tr');
  const cell = row === null ? undefined : within(row).getAllByRole('cell')[column];
  if (cell === undefined) throw new Error('no cell');
  return [...cell.querySelectorAll('[data-cell-line]')].map((line) => line.textContent);
}

test('a size cell is two lines: the size, then how long it lasts or its state', async () => {
  // 
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(lines(/^Gate/, 1)).toEqual(['30.0 GB', '≈ 10 days']);
  expect(lines(/^Gate/, 2)).toEqual(['10.0 GB', 'not estimated yet']);
  expect(lines(/^Yard/, 1)).toEqual(['20.0 GB', 'not recording']);
  expect(lines(/^Bakery/, 1)).toEqual(['7.00 GB', 'goes first for space']);
});

test('a deleted camera comes last, marked, and its footage goes first for space', async () => {
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(names().at(-1)).toBe('Bakerydeleted');
  expect(cells(/^Bakery/).slice(1, 3)).toEqual(['7.00 GB, goes first for space', '–']);

  // Sorted the other way, it is still last.
  await user.click(within(table()).getByRole('button', { name: /^Camera/ }));
  await user.click(within(table()).getByRole('button', { name: /^Camera/ }));
  expect(names().at(-1)).toBe('Bakerydeleted');
});

test('every column sorts, the sizes by size', async () => {
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });
  expect(names().slice(0, 2)).toEqual(['Gate', 'Yard']);

  await user.click(within(table()).getByRole('button', { name: /^High quality/ }));
  expect(names().slice(0, 2)).toEqual(['Yard', 'Gate']);
  expect(within(table()).getByRole('columnheader', { name: /^High quality/ })).toHaveAttribute(
    'aria-sort',
    'ascending',
  );

  await user.click(within(table()).getByRole('button', { name: /^High quality/ }));
  expect(names().slice(0, 2)).toEqual(['Gate', 'Yard']);
});

test('the event columns show only when some camera keeps event footage', async () => {
  const user = userEvent.setup();
  renderSection({
    ...STORAGE,
    streams: [
      stream('gate', 'main', 30, {
        eventUsedBytes: 8.2 * GB,
        eventOldest: new Date(NOW - 3.4 * DAY_MS).toISOString(),
      }),
      stream('gate', 'sub', 10),
    ],
    deletedCameras: [],
  });
  await user.click(toggle());

  expect(
    within(table())
      .getAllByRole('columnheader')
      .map((header) => header.textContent.replace(/The event footage.*$/, '')),
  ).toEqual(['Camera', 'High quality', 'Low quality', 'Events HQ', 'Events LQ', 'Oldest footage']);
  await within(table()).findByRole('cell', { name: /^Gate/ });
  expect(cells(/^Gate/).slice(3, 5)).toEqual(['8.20 GB, ≈ 3.4 days', '–']);
  expect(lines(/^Gate/, 3)).toEqual(['8.20 GB', '≈ 3.4 days']);
});

test('under fixed days the sizes go with how far back the footage reaches', async () => {
  const user = userEvent.setup();
  renderSection({
    ...STORAGE,
    strategy: 'days',
    streams: [
      stream('gate', 'main', 30, { estimatedDays: null, budgetBytes: 0 }),
      stream('gate', 'sub', 10, { estimatedDays: null, budgetBytes: 0, oldest: null }),
    ],
    deletedCameras: [],
  });
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(cells(/^Gate/).slice(1, 3)).toEqual(['30.0 GB, ≈ 5 days', '10.0 GB']);
});

test('past ten cameras a filter by name narrows the rows', async () => {
  const user = userEvent.setup();
  const many = Array.from({ length: 12 }, (_, index) =>
    stream(`cam-${String(index + 10)}`, 'main', index + 1),
  );
  renderSection({ ...STORAGE, streams: many, deletedCameras: [] });
  await user.click(toggle());

  await user.type(screen.getByRole('searchbox', { name: 'Filter cameras' }), 'cam-2');

  expect(names()).toEqual(['cam-20', 'cam-21']);
});

test('the popover line opens the section on this page and scrolls to it', () => {
  const scroll = vi.fn();
  Element.prototype.scrollIntoView = scroll;
  renderSection();
  expect(toggle()).toHaveAttribute('aria-expanded', 'false');

  act(() => {
    goToPerCamera();
  });

  expect(toggle()).toHaveAttribute('aria-expanded', 'true');
  expect(scroll).toHaveBeenCalledWith({ block: 'start' });
});

test('with ten cameras or fewer there is no filter', async () => {
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());

  expect(screen.queryByRole('searchbox')).toBeNull();
});
