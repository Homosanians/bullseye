import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PERMISSIONS, type FeedRow, type Me } from '../../api/types';
import { AREAS, type Area } from '../../screens/areas';
import { Events } from '../../screens/events/Events';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';

/*
 * The Events page's Plate and List filters (drawn by the plates module while it is
 * on), the read on a result, and an administrator's Add to list from it. The mock box's plates are
 * made up.
 */

vi.setConfig({ testTimeout: 30_000 });

const NOW = Date.now();
const area = AREAS.find((one) => one.id === 'events') as Area;

const VIEWER: Me = {
  id: 'viewer',
  name: 'Viewer',
  email: null,
  level: 'viewOnly',
  permissions: PERMISSIONS.filter((one) => one === 'live' || one === 'playback'),
  isAdmin: false,
  mustChangePassword: false,
};

/** A detection of the mock's vehicle whose plate the box read (QA2002, `object-plate-2`): a review item. */
const VEHICLE: FeedRow = {
  id: 'row-vehicle',
  show: 'detection',
  cameraId: 'gate',
  start: new Date(NOW - 40 * 60_000).toISOString(),
  end: new Date(NOW - 40 * 60_000 + 5_000).toISOString(),
  eventId: null,
  objectId: 'object-plate-2',
  reviewItemId: 'review-vehicle',
  source: 'server_analytics',
  kind: 'vehicle',
  label: 'vehicle',
  score: 0.9,
  zones: [],
};

beforeEach(() => {
  stubViewportWidth(1600);
  window.localStorage.clear();
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

/** The first read drawn in a result (a card or a row of the results list). */
async function resultRead(): Promise<HTMLElement> {
  return waitFor(() => {
    const found = document.querySelector<HTMLElement>(
      'li[data-event-id] [data-testid="module-read"]',
    );
    if (!found) throw new Error('No result with a read yet');
    return found;
  });
}

/** The mock box with plates on, every search noted, and the Detections feed holding `VEHICLE`. */
async function box() {
  const mock = createMockControlPlane(NOW);
  const searched: URL[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (url.pathname.endsWith('/search/events')) searched.push(url);
    if (url.pathname.endsWith('/feed') && url.searchParams.get('show') === 'detections') {
      return Response.json({ items: [VEHICLE] });
    }
    return mock.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  return { api, searched };
}

function renderEvents(api: ReturnType<typeof createApiClient>, path: string, me: Me = ADMIN_ME) {
  window.location.hash = `#/events${path}`;
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <LiveSocketContext value={fakeSockets().create}>
          <Events area={area} path={path} />
        </LiveSocketContext>
      </AsAdmin>
    </ApiContext>,
  );
  return userEvent.setup();
}

test('a plate the box cannot search is said in words, with the way to clear it, never the box’s own words', async () => {
  // An address made elsewhere (a bookmark, a link) can hold a text the field would not take: 34 characters.
  const { api } = await box();
  const user = renderEvents(api, `?show=all&text=${'A1'.repeat(17)}`);

  const alert = await screen.findByRole('alert');
  await waitFor(() => {
    expect(alert).toHaveTextContent(
      'This plate cannot be searched. Use up to 32 letters or digits; ? is one character and * any run.',
    );
  });
  expect(screen.queryByText(/cannot be used as it is|Give some letters/)).toBeNull();

  await user.click(screen.getByRole('button', { name: 'Clear the plate' }));
  // The search runs again without it: the address drops it, and the results come instead of the alert.
  await waitFor(() => {
    expect(new URLSearchParams(window.location.hash.split('?')[1]).has('text')).toBe(false);
  });
  await waitFor(() => {
    expect(screen.queryByRole('alert')).toBeNull();
  });
  expect(document.querySelector('li[data-event-id]')).not.toBeNull();
});

test('the plate field takes no more than the box searches', async () => {
  const { api } = await box();
  renderEvents(api, '?show=all');

  expect(await screen.findByRole('searchbox', { name: 'Plate' })).toHaveAttribute(
    'maxLength',
    '32',
  );
});

test('typing A12?BC45 sends text=A12?BC45', async () => {
  const { api, searched } = await box();
  const user = renderEvents(api, '?show=all');

  const plate = await screen.findByRole('searchbox', { name: 'Plate' });
  await user.type(plate, 'A12?BC45{Enter}');

  await waitFor(() => {
    expect(searched.some((url) => url.searchParams.get('text') === 'A12?BC45')).toBe(true);
  });
  // The address keeps it, so a bookmark finds the same plates.
  await waitFor(() => {
    expect(new URLSearchParams(window.location.hash.split('?')[1]).get('text')).toBe('A12?BC45');
  });
});

test('a part of a plate: the result says how it matched and marks the part; near matches are asked for', async () => {
  const { api, searched } = await box();
  const user = renderEvents(api, '?show=all');

  await user.type(await screen.findByRole('searchbox', { name: 'Plate' }), 's5o{Enter}');

  // XQ5507 holds 550 once folded (S as 5, O as 0): the result says so in words and marks it.
  const read = await waitFor(() => {
    const found = document.querySelector<HTMLElement>(
      'li[data-event-id] [data-testid="module-read"] mark',
    );
    if (!found) throw new Error('No marked read yet');
    return found.closest<HTMLElement>('[data-testid="module-read"]') as HTMLElement;
  });
  expect(within(read).getByText('550', { selector: 'mark' })).toBeInTheDocument();
  expect(read).toHaveTextContent('Part of the plate');
  expect(searched.every((url) => !url.searchParams.has('near'))).toBe(true);

  await user.click(screen.getByRole('switch', { name: 'Show near matches' }));
  await waitFor(() => {
    expect(searched.some((url) => url.searchParams.get('near') === 'true')).toBe(true);
  });
  expect(new URLSearchParams(window.location.hash.split('?')[1]).get('near')).toBe('1');
});

test('a list ticked sends its id, and a result shows its read in words', async () => {
  const { api, searched } = await box();
  const user = renderEvents(api, '?show=all');

  await user.click(await screen.findByRole('checkbox', { name: 'Staff' }));

  await waitFor(() => {
    expect(searched.some((url) => url.searchParams.getAll('list').includes('list-staff'))).toBe(
      true,
    );
  });
  // ZZ1001 is the mock's Grey van, on Staff: its read event is found, its plate as read on its card.
  const read = await resultRead();
  expect(read).toHaveTextContent('ZZ1001');
  expect(read).toHaveTextContent('Sure');
  // Don't (patterns/events.md): a percentage for the read, on its words or its picture.
  expect(read.closest('li')?.textContent).not.toMatch(/%/);
});

test('a review item with a read offers add to list to an admin', async () => {
  const { api } = await box();
  const user = renderEvents(api, '?show=detections');

  // The detection's card shows the plate its vehicle was read with.
  const card = await resultRead();
  expect(card).toHaveTextContent('QA2002');
  await user.click(card);

  const details = await waitFor(() => {
    const all = screen.getAllByTestId('module-read');
    const found = all.find((one) => within(one).queryByRole('button', { name: 'Add to list' }));
    if (!found) throw new Error('No details with Add to list yet');
    return found;
  });
  await user.click(within(details).getByRole('button', { name: 'Add to list' }));

  const dialog = await screen.findByRole('dialog', { name: 'Add QA2002 to a list' });
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  // Read again after: the read is on Staff now, in the details' Lists.
  await waitFor(() => {
    const now = screen
      .getAllByTestId('module-read')
      .find((one) => within(one).queryByRole('button', { name: 'Add to list' }));
    expect(now && within(now).getByText('Staff')).toBeInTheDocument();
  });
});

test('a viewer sees the read and no add to list', async () => {
  const { api } = await box();
  const user = renderEvents(api, '?show=detections', VIEWER);

  const card = await resultRead();
  await user.click(card);

  await waitFor(() => {
    expect(screen.getAllByTestId('module-read').length).toBeGreaterThan(1);
  });
  expect(screen.queryByRole('button', { name: 'Add to list' })).toBeNull();
});

test('a user with Manage on plates gets add to list without being an admin', async () => {
  const { api } = await box();
  const user = renderEvents(api, '?show=detections', {
    ...VIEWER,
    features: { cases: 'view', plates: 'manage' },
  });

  await user.click(await resultRead());
  await waitFor(() => {
    expect(screen.getAllByRole('button', { name: 'Add to list' }).length).toBeGreaterThan(0);
  });
});

test('a user without plates gets no Plate or List filter, and no read is asked', async () => {
  // Permissions layer 1 (review, 2026-11-11): the box refuses plates to them; the app does not ask.
  const mock = createMockControlPlane(NOW);
  const reads: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (url.pathname.endsWith('/plates/reads')) reads.push(url.search);
    if (url.pathname.endsWith('/feed') && url.searchParams.get('show') === 'detections') {
      return Response.json({ items: [VEHICLE] });
    }
    return mock.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  renderEvents(api, '?show=detections', { ...VIEWER, features: { cases: 'view', plates: 'none' } });

  await waitFor(() => {
    expect(document.querySelector('li[data-event-id]')).not.toBeNull();
  });
  expect(screen.queryByRole('searchbox', { name: 'Plate' })).toBeNull();
  expect(screen.queryByRole('checkbox', { name: 'Staff' })).toBeNull();
  expect(screen.queryByTestId('module-read')).toBeNull();
  expect(reads).toEqual([]);
});
