import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { leadInOf, playFromMs } from '../../events/playFrom';
import type { Area } from '../../screens/areas';
import { liveHref } from '../../screens/liveAddress';
import { dayHeading } from '../../screens/search/EventResults';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { formatDateWords } from '../../time/boxTime';
import { Faces } from './Faces';
import manifest from './manifest.json';

/*
 * The Unknown faces tab (screen 2): a grid of groups of similar faces,
 * and a group opened beside it (a bottom sheet on a phone) with every time it was seen, by day, so
 * the faces that are someone else are ticked and split off. Against the mock, whose faces are made
 * up: group-1 seen 6 times on the Gate and the Dune, smaller groups on other cameras.
 */

const NOW = Date.now();

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

const AREA: Area = {
  id: 'faces',
  label: 'Faces',
  icon: ScanFace,
  group: 'main',
  screen: Faces,
  module: 'faces',
};

async function box() {
  const mock = createMockControlPlane(NOW, { catalogued: manifest.models });
  const api = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } });
  return api;
}

function renderUnknown(api: ApiClient, { width = 1440, me = ADMIN_ME } = {}) {
  stubViewportWidth(width);
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <Faces area={AREA} path="unknown" />
      </AsAdmin>
    </ApiContext>,
  );
  return user;
}

type User = ReturnType<typeof userEvent.setup>;

const tiles = async () =>
  within(await screen.findByRole('list', { name: 'Unknown faces' })).getAllByRole('listitem');

/** The tile whose open button is named by its sightings, "6 sightings, …". */
const tileOf = async (count: number) => {
  const found = (await tiles()).find((tile) =>
    within(tile).queryByRole('button', { name: new RegExp(`^${String(count)} sightings`) }),
  );
  if (!found) throw new Error(`no group of ${String(count)} sightings`);
  return found;
};

/** Opens the group of `count` sightings: the docked panel beside the grid, named by them. */
async function open(user: User, count: number) {
  const tile = await tileOf(count);
  await user.click(within(tile).getByRole('button', { name: /sightings/ }));
  return screen.findByRole('complementary', { name: `${String(count)} sightings` });
}

const viewer = {
  ...ADMIN_ME,
  isAdmin: false,
  level: 'viewOnly',
  features: { faces: 'view' },
} as const;

test('a tile shows the face, its camera or how many cameras, the count, and Identify', async () => {
  const api = await box();
  renderUnknown(api);
  const big = await tileOf(6);
  expect(within(big).getByText('2 cameras')).toBeInTheDocument();
  expect(within(big).getByText('6')).toBeInTheDocument();
  expect(within(big).getByRole('button', { name: 'Identify' })).toBeInTheDocument();
  const porch = await tileOf(3);
  expect(within(porch).getByText('Porch')).toBeInTheDocument();
  // No middle dot, no long dates on a tile: the days are the opened group's.
  for (const tile of await tiles()) expect(tile).not.toHaveTextContent('·');
});

test('the grid is the most seen first, or the most recent, and Last 7 days by default', async () => {
  const api = await box();
  const user = renderUnknown(api);
  await tileOf(6);
  const named = (tile: HTMLElement) =>
    within(tile).getAllByRole('button')[0]?.getAttribute('aria-label') ?? '';
  expect(named((await tiles())[0] as HTMLElement)).toMatch(/^6 sightings/);
  // A group last seen ten days ago is past Last 7 days.
  expect((await tiles()).some((tile) => named(tile).startsWith('2 sightings, Yard'))).toBe(false);

  await user.click(screen.getByRole('radio', { name: 'Most recent' }));
  expect(named((await tiles())[0] as HTMLElement)).toMatch(/^1 sighting, Gate/);

  await user.click(screen.getByRole('combobox', { name: 'Seen in' }));
  await user.click(await screen.findByRole('option', { name: 'Any time' }));
  await waitFor(async () => {
    expect((await tiles()).some((tile) => named(tile).startsWith('2 sightings, Yard'))).toBe(true);
  });
});

test('a group opened says its sightings, cameras and days, and lists every sighting by day with a play link', async () => {
  const api = await box();
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  const [found] = (await api.listUnknownFaceGroups()).items.filter((group) => group.count === 6);
  if (!found) throw new Error('no group of 6 in the mock');
  const day = (at: string) => formatDateWords(at, { year: false });
  expect(
    within(panel).getByText(`2 cameras, ${day(found.firstAt)} to ${day(found.lastAt)}`),
  ).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: 'Identify' })).toBeInTheDocument();

  const { items } = await api.listUnknownFaceGroupSightings(found.id);
  expect(items).toHaveLength(6);
  const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  for (const heading of new Set(
    items.map((one) => dayHeading(Date.parse(one.at), Date.now(), zone)),
  )) {
    expect(within(panel).getByText(heading)).toBeInTheDocument();
  }
  expect(within(panel).getAllByRole('checkbox')).toHaveLength(6);
  const links = within(panel).getAllByRole('link');
  for (const one of items) {
    expect(
      links.some(
        (link) =>
          link.getAttribute('href') ===
          liveHref(one.camera, playFromMs(Date.parse(one.at), leadInOf(ADMIN_ME))),
      ),
    ).toBe(true);
  }
});

test('ticking two sightings splits them off into a group of their own', async () => {
  const api = await box();
  const splitting = vi.spyOn(api, 'splitFaceGroup');
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  expect(within(panel).getByRole('button', { name: /^Split off/ })).toBeDisabled();

  const boxes = within(panel).getAllByRole('checkbox');
  await user.click(boxes[1] as HTMLElement);
  await user.click(boxes[2] as HTMLElement);
  const split = within(panel).getByRole('button', { name: 'Split off 2' });
  expect(split).toBeEnabled();
  await user.click(split);

  // The panel follows the faces left in the group; the two are a group of their own in the grid.
  expect(await screen.findByRole('complementary', { name: '4 sightings' })).toBeInTheDocument();
  expect(splitting).toHaveBeenCalledTimes(1);
  const [groupId, request] = splitting.mock.calls[0] ?? [];
  expect(groupId).toBe('group-1');
  expect(request?.sightingIds).toHaveLength(2);
  const [found] = (await api.listUnknownFaceGroups()).items.filter((group) => group.count === 4);
  expect(found?.id).toBe('group-1');
  expect(await tileOf(2)).toBeInTheDocument();
});

test('no face is ticked while others are being split off: the ticks go with the answer', async () => {
  const api = await box();
  vi.spyOn(api, 'splitFaceGroup').mockReturnValue(new Promise(() => undefined));
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  const boxes = within(panel).getAllByRole('checkbox');
  await user.click(boxes[1] as HTMLElement);
  await user.click(within(panel).getByRole('button', { name: 'Split off 1' }));
  for (const one of boxes) expect(one).toBeDisabled();
  expect(within(panel).getByRole('button', { name: 'Select all' })).toBeDisabled();
});

test("the opened group's Identify opens the one picker for the whole group", async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceGroupToPerson');
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  await user.click(within(panel).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  await user.click(await within(dialog).findByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(adding).toHaveBeenCalledWith('group-1', { identityId: 'person-b' });
  });
  // Named once: the group goes, and its panel with it.
  await waitFor(() => {
    expect(screen.queryByRole('complementary', { name: '6 sightings' })).toBeNull();
  });
});

test('on a phone the group opens in a bottom sheet', async () => {
  const api = await box();
  const user = renderUnknown(api, { width: 390 });
  const tile = await tileOf(6);
  await user.click(within(tile).getByRole('button', { name: /sightings/ }));
  const sheet = await screen.findByRole('dialog', { name: '6 sightings' });
  expect(within(sheet).getAllByRole('checkbox')).toHaveLength(6);
  expect(within(sheet).getByRole('button', { name: /^Split off/ })).toBeInTheDocument();
});

test('Select all leaves the group its best face, so Split off never takes the whole group', async () => {
  // PR 548 review: Select all ticked every row and Bullseye refused the split.
  const api = await box();
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  await within(panel).findAllByRole('checkbox');
  await user.click(within(panel).getByRole('button', { name: 'Select all' }));
  const boxes = within(panel).getAllByRole<HTMLInputElement>('checkbox');
  expect(boxes.filter((one) => one.checked)).toHaveLength(5);
  expect(within(panel).getByRole('button', { name: 'Split off 5' })).toBeEnabled();
});

test('with every face ticked Split off waits and says to leave one', async () => {
  const api = await box();
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  for (const one of await within(panel).findAllByRole('checkbox')) await user.click(one);
  expect(within(panel).getByRole('button', { name: 'Split off 6' })).toBeDisabled();
  expect(within(panel).getByText('Leave one in the group')).toBeInTheDocument();
});

test('the footer says how many are ticked on the left of Split off', async () => {
  const api = await box();
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  const boxes = await within(panel).findAllByRole('checkbox');
  await user.click(boxes[0] as HTMLElement);
  await user.click(boxes[1] as HTMLElement);
  const split = within(panel).getByRole('button', { name: 'Split off 2' });
  const count = within(panel).getByText('2 selected');
  expect(split.closest('div')).toContainElement(count);
});

test('the opened group draws its face once, and the about tip sits in the toolbar', async () => {
  const api = await box();
  const user = renderUnknown(api);
  const panel = await open(user, 6);
  const boxes = await within(panel).findAllByRole('checkbox');
  expect(panel.querySelectorAll('[data-still]')).toHaveLength(boxes.length);
  const toolbar = screen.getByRole('radiogroup', { name: 'Order' }).parentElement as HTMLElement;
  expect(within(toolbar).getByRole('button', { name: /^More about/ })).toBeInTheDocument();
});

test('a viewer opens a group but neither names nor splits it', async () => {
  const api = await box();
  const user = renderUnknown(api, { me: viewer });
  const big = await tileOf(6);
  expect(within(big).queryByRole('button', { name: 'Identify' })).toBeNull();
  const panel = await open(user, 6);
  expect(within(panel).queryByRole('checkbox')).toBeNull();
  expect(within(panel).queryByRole('button', { name: /Split off/ })).toBeNull();
  expect(within(panel).queryByRole('button', { name: 'Identify' })).toBeNull();
  expect(within(panel).getAllByRole('link').length).toBeGreaterThan(0);
});
