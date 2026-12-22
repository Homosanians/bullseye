import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { DeletedCameraFootage, Me, StorageHealth, StreamEstimate } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { formatClock, formatDateWords } from '../../time/boxTime';
import { goToPerCamera, StoragePerCamera } from './StoragePerCamera';
import { cssClass } from '../../test/cssClass';
import tableStyles from '../../components/Table.module.css';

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
  ).toEqual(['Camera', 'HQ', 'LQ', 'Oldest footage']);
  await within(table()).findByRole('cell', { name: /^Gate/ });
  const gate = cells(/^Gate/);
  expect(gate[1]).toBe('30.0 GB, 5 d, 100 d expected');
  expect(gate[2]).toBe('10.0 GB, 5 d, 100 d expected');
  // One date style on the page: the timeline's words, then the time.
  const oldest = new Date(NOW - 5 * DAY_MS).toISOString();
  expect(gate[3]).toBe(`${formatDateWords(oldest)}, ${formatClock(oldest)}`);
  expect(cells(/^Yard/).slice(1, 3)).toEqual(['20.0 GB, not recording', '–']);
});

test('HQ, LQ, Events HQ and Events LQ say what is kept and what is expected as the Retention rows do, one number where they are alike, never "≈"', async () => {
  // Look C: the age of the oldest footage of the stream and kind, then what is expected.
  const user = userEvent.setup();
  renderSection({
    ...STORAGE,
    streams: [
      stream('gate', 'main', 30, {
        eventUsedBytes: 8.2 * GB,
        eventOldest: new Date(NOW - 3.4 * DAY_MS).toISOString(),
      }),
      // At its limit: as old as its space holds.
      stream('gate', 'sub', 10, { oldest: new Date(NOW - 100 * DAY_MS).toISOString() }),
    ],
    deletedCameras: [],
  });
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(
    within(table())
      .getAllByRole('columnheader')
      .map((header) => header.textContent.replace(/The event footage.*$/, '')),
  ).toEqual(['Camera', 'HQ', 'LQ', 'Events HQ', 'Events LQ', 'Oldest footage']);
  // No event rate is reported here, so the event column says only what is kept.
  // 100 GB at 1 GB a day holds 100 days; the oldest high quality footage is 5 days old.
  expect(lines(/^Gate/, 1)).toEqual(['30.0 GB', '5 d, 100 d expected']);
  expect(lines(/^Gate/, 2)).toEqual(['10.0 GB', '100 d']);
  expect(lines(/^Gate/, 3)).toEqual(['8.20 GB', '3 d']);
  expect(cells(/^Gate/)[4]).toBe('None');
  expect(table().textContent).not.toMatch(/≈/);
});

/** A cell's visible lines: the size first, then its second fact. */
function lines(name: RegExp, column: number): string[] {
  const row = within(table()).getByRole('cell', { name }).closest('tr');
  const cell = row === null ? undefined : within(row).getAllByRole('cell')[column];
  if (cell === undefined) throw new Error('no cell');
  return [...cell.querySelectorAll('[data-cell-line]')].map((line) => line.textContent);
}

test('a size cell is two lines: the size, then how long it lasts or its state', async () => {
  // The size on the first line, how long it lasts on a second, smaller and quieter one.
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(lines(/^Gate/, 1)).toEqual(['30.0 GB', '5 d, 100 d expected']);
  expect(lines(/^Gate/, 2)).toEqual(['10.0 GB', '5 d, 100 d expected']);
  expect(lines(/^Yard/, 1)).toEqual(['20.0 GB', 'not recording']);
  expect(lines(/^Bakery/, 1)).toEqual(['7.00 GB', 'goes first for space']);
});

test('a deleted camera comes last, marked, and its footage goes first for space', async () => {
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(names().at(-1)).toBe('BakerydeletedDelete footage');
  expect(cells(/^Bakery/).slice(1, 3)).toEqual(['7.00 GB, goes first for space', '–']);

  // Sorted the other way, it is still last.
  await user.click(within(table()).getByRole('button', { name: /^Camera/ }));
  await user.click(within(table()).getByRole('button', { name: /^Camera/ }));
  expect(names().at(-1)).toBe('BakerydeletedDelete footage');
});

test('every column sorts, the sizes by size', async () => {
  const user = userEvent.setup();
  renderSection();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });
  expect(names().slice(0, 2)).toEqual(['Gate', 'Yard']);

  await user.click(within(table()).getByRole('button', { name: /^HQ/ }));
  expect(names().slice(0, 2)).toEqual(['Yard', 'Gate']);
  expect(within(table()).getByRole('columnheader', { name: /^HQ/ })).toHaveAttribute(
    'aria-sort',
    'ascending',
  );

  await user.click(within(table()).getByRole('button', { name: /^HQ/ }));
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
  ).toEqual(['Camera', 'HQ', 'LQ', 'Events HQ', 'Events LQ', 'Oldest footage']);
  await within(table()).findByRole('cell', { name: /^Gate/ });
  expect(cells(/^Gate/).slice(3, 5)).toEqual(['8.20 GB, 3 d', 'None']);
  expect(lines(/^Gate/, 3)).toEqual(['8.20 GB', '3 d']);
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

  expect(cells(/^Gate/).slice(1, 3)).toEqual(['30.0 GB, 5 d of up to 30 d', '10.0 GB, up to 30 d']);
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

/** The section as an admin sees it, its deleted camera's footage asked about and deleted through `answers`. */
function renderAsAdmin(
  answers: {
    preview?: () => Promise<DeletedCameraFootage>;
    remove?: () => Promise<DeletedCameraFootage>;
  } = {},
  me: Me = ADMIN_ME,
) {
  const box = createMockControlPlane();
  const footage = (left: number): DeletedCameraFootage => ({
    cameraId: 'nvt-3',
    name: 'Bakery',
    deletedBytes: 7 * GB,
    deletedSegments: 420,
    keptBytes: left,
    keptSegments: left === 0 ? 0 : 6,
    cases: left === 0 ? 0 : 1,
    leftBytes: left,
  });
  const preview = vi.fn(answers.preview ?? (() => Promise.resolve(footage(0))));
  const remove = vi.fn(answers.remove ?? (() => Promise.resolve(footage(0))));
  const api = {
    ...createApiClient({ fetch: box.fetch }),
    getDeletedCameraFootage: preview,
    deleteDeletedCameraFootage: remove,
  };
  render(
    <AsAdmin me={me}>
      <ApiContext value={api}>
        <StoragePerCamera storage={STORAGE} now={NOW} />
      </ApiContext>
    </AsAdmin>,
  );
  return { preview, remove, footage };
}

const deleteFootage = () => screen.getByRole('button', { name: 'Delete footage of Bakery' });

test("an admin gets Delete footage on a deleted camera's row only", async () => {
  const user = userEvent.setup();
  renderAsAdmin();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  const bakery = within(table())
    .getByRole('cell', { name: /^Bakery/ })
    .closest('tr');
  expect(bakery).not.toBeNull();
  expect(
    within(bakery as HTMLElement).getByRole('button', { name: 'Delete footage of Bakery' }),
  ).toBeInTheDocument();
  expect(within(table()).getAllByRole('button', { name: 'Delete footage of Bakery' })).toHaveLength(
    1,
  );
});

test("a deleted camera's whole name and its Delete footage share the first cell, with no column past the edge", async () => {
  const user = userEvent.setup();
  renderAsAdmin();
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  // No trailing Actions column for a wide table to push past the card's edge.
  expect(
    within(table())
      .getAllByRole('columnheader')
      .map((header) => header.textContent),
  ).toEqual(['Camera', 'HQ', 'LQ', 'Oldest footage']);
  const bakery = within(table()).getByRole('cell', { name: /^Bakery/ });
  const row = bakery.closest('tr') as HTMLElement;
  // The name's cell is the row's first, the one that never scrolls out of view.
  expect(within(row).getAllByRole('cell')[0]).toBe(bakery);
  // The name is there whole, on its own line, not cut to a letter beside its badge.
  const name = within(bakery).getByText('Bakery');
  expect(name.textContent).toBe('Bakery');
  expect(name).not.toContainElement(within(bakery).getByText('deleted'));
  // The action is in the same cell, under the name, with its words.
  const action = within(bakery).getByRole('button', { name: 'Delete footage of Bakery' });
  expect(action.textContent).toBe('Delete footage');
  expect(within(row).getAllByRole('cell').at(-1)).not.toContainElement(action);
  // The first column stays in view while the figures scroll sideways under it.
  expect(bakery).toHaveClass(cssClass(tableStyles, 'stickyCell'));
  expect(within(table()).getByRole('columnheader', { name: /^Camera/ })).toHaveClass(
    cssClass(tableStyles, 'stickyCell'),
  );
  expect(within(row).getAllByRole('cell')[1]).not.toHaveClass(cssClass(tableStyles, 'stickyCell'));
});

test('someone who is not an admin gets no Delete footage', async () => {
  const user = userEvent.setup();
  renderAsAdmin({}, { ...ADMIN_ME, isAdmin: false, level: 'viewOnly' });
  await user.click(toggle());
  await within(table()).findByRole('cell', { name: /^Gate/ });

  expect(screen.queryByRole('button', { name: /^Delete footage/ })).toBeNull();
});

test('the confirmation names the camera and the size, says it cannot be undone and what cases keep', async () => {
  const user = userEvent.setup();
  const { preview, footage } = renderAsAdmin({
    preview: () => Promise.resolve({ ...footage0(), keptBytes: 2 * GB, keptSegments: 6, cases: 1 }),
  });
  await user.click(toggle());
  await user.click(deleteFootage());

  const dialog = await screen.findByRole('dialog', { name: 'Delete footage of Bakery?' });
  expect(dialog).toHaveTextContent(
    'Bullseye deletes 7.00 GB of recordings and event footage of Bakery.',
  );
  expect(dialog).toHaveTextContent('This cannot be undone.');
  expect(await within(dialog).findByText(/1 open case holds 2.00 GB of it/)).toBeInTheDocument();
  expect(preview).toHaveBeenCalledWith('nvt-3');
  expect(footage).toBeTypeOf('function');
});

test('with no case holding any of it, the confirmation says all of it goes', async () => {
  const user = userEvent.setup();
  renderAsAdmin();
  await user.click(toggle());
  await user.click(deleteFootage());

  const dialog = await screen.findByRole('dialog');
  expect(await within(dialog).findByText('No open case holds any of it.')).toBeInTheDocument();
});

test('confirming keeps the button busy until Bullseye answers, then the dialog closes and the row goes', async () => {
  const user = userEvent.setup();
  let finish: (value: DeletedCameraFootage) => void = () => undefined;
  const { remove } = renderAsAdmin({
    remove: () =>
      new Promise<DeletedCameraFootage>((resolve) => {
        finish = resolve;
      }),
  });
  await user.click(toggle());
  await user.click(deleteFootage());
  const dialog = await screen.findByRole('dialog');

  await user.click(within(dialog).getByRole('button', { name: 'Delete footage' }));

  expect(remove).toHaveBeenCalledWith('nvt-3');
  expect(within(dialog).getByRole('button', { name: 'Delete footage' })).toHaveAttribute(
    'aria-busy',
    'true',
  );
  await act(async () => {
    finish(footage0());
    await Promise.resolve();
  });
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(within(table()).queryByRole('cell', { name: /^Bakery/ })).toBeNull();
  expect(screen.queryByRole('status', { name: /deleted/i })).toBeNull();
});

test('footage cases keep leaves the row', async () => {
  const user = userEvent.setup();
  renderAsAdmin({ remove: () => Promise.resolve({ ...footage0(), leftBytes: 2 * GB }) });
  await user.click(toggle());
  await user.click(deleteFootage());
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete footage' }),
  );

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(within(table()).getByRole('cell', { name: /^Bakery/ })).toBeInTheDocument();
});

test('a refusal is marked on the link and the row stays', async () => {
  const user = userEvent.setup();
  renderAsAdmin({
    remove: () => Promise.reject(new Error('Some of the footage could not be deleted')),
  });
  await user.click(toggle());
  await user.click(deleteFootage());
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete footage' }),
  );

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(deleteFootage()).toHaveAttribute('data-save-failed');
  expect(within(table()).getByRole('cell', { name: /^Bakery/ })).toBeInTheDocument();
});

function footage0(): DeletedCameraFootage {
  return {
    cameraId: 'nvt-3',
    name: 'Bakery',
    deletedBytes: 7 * GB,
    deletedSegments: 420,
    keptBytes: 0,
    keptSegments: 0,
    cases: 0,
    leftBytes: 0,
  };
}

test("a camera's figures are read again after a save", async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  const storage: StorageHealth = {
    ...STORAGE,
    streams: [stream('gate', 'main', 30), stream('gate', 'sub', 10)],
    deletedCameras: [],
  };
  const { rerender } = render(
    <ApiContext value={client}>
      <StoragePerCamera storage={storage} now={NOW} refresh={0} />
    </ApiContext>,
  );
  await user.click(toggle());
  await waitFor(() => {
    expect(lines(/^Gate/, 1)).toEqual(['30.0 GB', '5 d, 100 d expected']);
  });
  await client.updateCameraSettings('gate', { values: { 'retention.cap_regular_hq': 12 } });
  rerender(
    <ApiContext value={client}>
      <StoragePerCamera storage={storage} now={NOW} refresh={1} />
    </ApiContext>,
  );
  await waitFor(() => {
    expect(lines(/^Gate/, 1)).toEqual(['30.0 GB', 'up to 12 h']);
  });
});

test('an event column says None where no event footage is kept apart, not the dash of an unknown age', async () => {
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
  await within(table()).findByRole('cell', { name: /^Gate/ });
  expect(cells(/^Gate/)[4]).toBe('None');
});

test('a camera whose settings cannot be read shows its sizes without figures, as the range leaves it out', async () => {
  const user = userEvent.setup();
  renderSection({
    ...STORAGE,
    streams: [stream('no-such-camera', 'main', 30)],
    deletedCameras: [],
  });
  await user.click(toggle());
  const row = (await within(table()).findByRole('cell', { name: /no-such-camera/ })).closest('tr');
  if (row === null) throw new Error('no row');
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(lines(/no-such-camera/, 1)).toEqual(['30.0 GB']);
});
