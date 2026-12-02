import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { FaceSightingsQuery } from '../../api/types';
import type { Area } from '../../screens/areas';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { Faces } from './Faces';
import { FaceSightings } from './FaceSightings';
import manifest from './manifest.json';

/*
 * Correcting a face in place, at 390 px against the mock (made-up people
 * "Person A" and "Person B"): an edit on a row updates that row alone, never the whole list; a
 * person's sightings come in two lists, those that can be a sample and those too small or unclear;
 * every named sighting offers Not <name> and Move to…, shows the sample it matched, and a face
 * split off from a person asks before it is added to them.
 */

const NOW = Date.now();

beforeEach(() => {
  stubViewportWidth(390);
});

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

/** The mock's sightings, two to a page, so Show more has pages to keep. */
function paged(api: ApiClient): ApiClient {
  return {
    ...api,
    listFaceSightings: async (query: FaceSightingsQuery = {}) => {
      if (query.objects !== undefined || query.identity !== undefined)
        return api.listFaceSightings(query);
      const all = await api.listFaceSightings({});
      const from = query.cursor === undefined ? 0 : Number(query.cursor);
      const next = from + 2 < all.items.length ? String(from + 2) : null;
      return { items: all.items.slice(from, from + 2), next };
    },
  };
}

function renderFaces(api: ApiClient, path = '') {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <Faces area={AREA} path={path} />
      </AsAdmin>
    </ApiContext>,
  );
  return user;
}

type User = ReturnType<typeof userEvent.setup>;

const sightingsList = () => screen.findByRole('list', { name: 'Recent sightings' });

async function openPerson(user: User, name: string) {
  const list = await screen.findByRole('list', { name: 'People' });
  await user.click(within(list).getByRole('button', { name: new RegExp(`^${name}`) }));
  return screen.findByRole('region', { name });
}

/** The two lists of a person's Seen N times. */
async function seenLists(name: string) {
  const seen = await screen.findByRole('region', { name: `Sightings of ${name}` });
  const fit = await within(seen).findByRole('list', { name: 'Can be a sample' });
  const rest = await within(seen).findByRole('list', { name: 'Too small or unclear' });
  return { seen, fit, rest };
}

/** Opens a row's or tile's "⋯" and picks a command. */
async function command(user: User, where: HTMLElement, name: string | RegExp) {
  await user.click(within(where).getByRole('button', { name: 'More for this sighting' }));
  await user.click(await screen.findByRole('menuitem', { name }));
}

test('Identify on a row of Recent sightings names that row in place, keeping the pages read', async () => {
  const base = await box();
  const api = paged(base);
  const reading = vi.spyOn(api, 'listFaceSightings');
  const user = renderFaces(api, 'sightings');
  const list = await sightingsList();
  await user.click(await screen.findByRole('button', { name: 'Show more' }));
  const row = await within(list).findByTestId('sighting-face-3');
  const pagesRead = () => reading.mock.calls.filter(([query]) => query?.objects === undefined);
  expect(pagesRead()).toHaveLength(2);

  await user.click(within(row).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  // The row says Person B; every row read before is still there, and no page was read again.
  await waitFor(() => {
    expect(within(list).getByTestId('sighting-face-3')).toHaveTextContent('Person B');
  });
  expect(within(list).getAllByRole('listitem')).toHaveLength(4);
  expect(pagesRead()).toHaveLength(2);
  expect(screen.queryByRole('status', { name: 'Recent sightings' })).toBeNull();
});

/** The mock's sightings for any query, one to a page, so Show more has pages to keep. */
function onePerPage(api: ApiClient): ApiClient {
  return {
    ...api,
    listFaceSightings: async (query: FaceSightingsQuery = {}) => {
      if (query.objects !== undefined) return api.listFaceSightings(query);
      const { cursor, ...asked } = query;
      const all = await api.listFaceSightings(asked);
      const from = cursor === undefined ? 0 : Number(cursor);
      const next = from + 1 < all.items.length ? String(from + 1) : null;
      return { items: all.items.slice(from, from + 1), next };
    },
  };
}

function renderSightings(api: ApiClient, query: FaceSightingsQuery) {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <FaceSightings query={query} />
      </AsAdmin>
    </ApiContext>,
  );
  return user;
}

test('a row named under the Unknown filter leaves the list, the other rows and pages kept', async () => {
  const api = onePerPage(await box());
  const reading = vi.spyOn(api, 'listFaceSightings');
  const user = renderSightings(api, { unknown: true });
  const list = await sightingsList();
  await user.click(await screen.findByRole('button', { name: 'Show more' }));
  const row = await within(list).findByTestId('sighting-face-3');
  const kept = within(list).getByTestId('sighting-face-2');
  const pagesRead = () => reading.mock.calls.filter(([query]) => query?.objects === undefined);
  expect(pagesRead()).toHaveLength(2);

  await user.click(within(row).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  // Named now, it is no unknown face: it leaves, never shown with its new name.
  await waitFor(() => {
    expect(within(list).queryByTestId('sighting-face-3')).toBeNull();
  });
  expect(within(list).queryByText('Person B')).toBeNull();
  // The row before it is the same row, not drawn again, and no page was read again.
  expect(within(list).getByTestId('sighting-face-2')).toBe(kept);
  expect(pagesRead()).toHaveLength(2);
});

test("a row taken off the person under that person's filter leaves the list, the other rows and pages kept", async () => {
  const api = onePerPage(await box());
  const reading = vi.spyOn(api, 'listFaceSightings');
  const user = renderSightings(api, { identity: 'person-a' });
  const list = await sightingsList();
  await user.click(await screen.findByRole('button', { name: 'Show more' }));
  const row = await within(list).findByTestId('sighting-face-1');
  const kept = await within(list).findByTestId('sighting-face-4');
  const pagesRead = () => reading.mock.calls.filter(([query]) => query?.objects === undefined);
  expect(pagesRead()).toHaveLength(2);

  await command(user, row, 'Not Person A');
  const dialog = await screen.findByRole('dialog', { name: 'Not Person A' });
  await user.click(within(dialog).getByRole('button', { name: 'Not Person A' }));

  // Unknown now, it is no longer Person A's: it leaves, never shown as Unknown here.
  await waitFor(() => {
    expect(within(list).queryByTestId('sighting-face-1')).toBeNull();
  });
  expect(within(list).getByTestId('sighting-face-4')).toBe(kept);
  expect(pagesRead()).toHaveLength(2);
});

test("a person's sightings are two lists: those that can be a sample, and those too small or unclear with why", async () => {
  const api = await box();
  const user = renderFaces(api);
  await openPerson(user, 'Person A');
  const { fit, rest } = await seenLists('Person A');

  // face-1 (120 px) can be a sample; face-4 (70 px) cannot, and offers no add.
  const [large] = within(fit).getAllByRole('listitem');
  expect(within(large as HTMLElement).getByRole('button', { name: 'Add as sample' })).toBeEnabled();
  const [small] = within(rest).getAllByRole('listitem');
  expect(within(small as HTMLElement).queryByRole('button', { name: 'Add as sample' })).toBeNull();

  await user.click(within(small as HTMLElement).getByRole('button', { name: /^Why/ }));
  expect(await screen.findByText('Too small: 70 px, needs 80')).toBeInTheDocument();
});

test('Not <name> takes a sighting off the person in place, and offers to remove the sample it matched', async () => {
  const api = await box();
  const notPerson = vi.spyOn(api, 'notFaceSighting');
  const removing = vi.spyOn(api, 'removeFaceSample');
  const reading = vi.spyOn(api, 'listFaceSightings');
  const user = renderFaces(api);
  await openPerson(user, 'Person A');
  const { fit } = await seenLists('Person A');
  const [tile] = within(fit).getAllByRole('listitem');
  const reads = reading.mock.calls.length;

  await command(user, tile as HTMLElement, 'Not Person A');
  const dialog = await screen.findByRole('dialog', { name: 'Not Person A' });
  // The sample it matched is shown, and can go with it.
  expect(within(dialog).getByRole('img', { name: /Matched sample/ })).toBeInTheDocument();
  await user.click(within(dialog).getByRole('checkbox', { name: 'Remove that sample too' }));
  await user.click(within(dialog).getByRole('button', { name: 'Not Person A' }));

  await waitFor(() => {
    expect(notPerson).toHaveBeenCalledWith('face-1', { identityId: 'person-a' });
  });
  expect(removing).toHaveBeenCalledWith('person-a', 'sample-a1');
  // Its list had only this face: it goes with it.
  await waitFor(() => {
    expect(screen.queryByRole('list', { name: 'Can be a sample' })).toBeNull();
  });
  // Taken off in place: the person's sightings were not read again (the last 24 hours may be).
  expect(
    reading.mock.calls
      .slice(reads)
      .filter(([query]) => query?.identity !== undefined && query.from === undefined),
  ).toHaveLength(0);
});

test('Not <name> that takes but whose sample removal fails updates the row at once and says so on it', async () => {
  const api = await box();
  const notPerson = vi.spyOn(api, 'notFaceSighting');
  vi.spyOn(api, 'removeFaceSample').mockRejectedValue(
    new ApiError({ type: 'about:blank', title: 'The disk is full', status: 500 }),
  );
  const user = renderFaces(api, 'sightings');
  const list = await sightingsList();
  const row = await within(list).findByTestId('sighting-face-1');

  await command(user, row, 'Not Person A');
  const dialog = await screen.findByRole('dialog', { name: 'Not Person A' });
  await user.click(within(dialog).getByRole('checkbox', { name: 'Remove that sample too' }));
  await user.click(within(dialog).getByRole('button', { name: 'Not Person A' }));

  // The Not took: the row is Unknown at once, the dialog is gone, and the row says the sample
  // was not removed and why.
  await waitFor(() => {
    expect(within(list).getByTestId('sighting-face-1')).toHaveTextContent('Unknown');
  });
  expect(screen.queryByRole('dialog', { name: 'Not Person A' })).toBeNull();
  const updated = within(list).getByTestId('sighting-face-1');
  expect(
    within(updated).getByText(/Not Person A is done, but that sample was not removed\./),
  ).toHaveTextContent('The disk is full');
  expect(notPerson).toHaveBeenCalledTimes(1);
});

/** Makes `matchMedia` answer as a wide window with a touch screen: a coarse pointer. */
function stubWideTouch(): void {
  stubViewportWidth(1440);
  const wide = window.matchMedia.bind(window);
  vi.stubGlobal('matchMedia', (query: string) => {
    const answer = wide(query);
    return {
      matches: query.includes('pointer: coarse') || answer.matches,
      media: query,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    };
  });
}

/** The Too small tile of Person A's Seen N times (face-4: an (i) and a manager's "⋯"). */
async function unfitTile(user: User) {
  await openPerson(user, 'Person A');
  const { rest } = await seenLists('Person A');
  const [tile] = within(rest).getAllByRole('listitem');
  return tile as HTMLElement;
}

test.each([
  ['a phone (under 600 px)', () => undefined],
  ['a touch screen (a coarse pointer)', stubWideTouch],
])("a tile's ⋯ opens its actions in a sheet on %s", async (_where, stub) => {
  stub();
  const api = await box();
  const user = renderFaces(api);
  const tile = await unfitTile(user);

  await user.click(within(tile).getByRole('button', { name: 'More for this sighting' }));

  const sheet = await screen.findByRole('dialog', { name: 'More for this sighting' });
  expect(within(sheet).getByRole('menuitem', { name: 'Not Person A' })).toBeInTheDocument();
  expect(within(sheet).getByRole('menuitem', { name: 'Move to…' })).toBeInTheDocument();
  expect(tile).not.toContainElement(sheet);
});

test("on a desktop a tile's (i) and ⋯ sit under the face, and its menu opens there, not over it", async () => {
  stubViewportWidth(1440);
  const api = await box();
  const user = renderFaces(api);
  const tile = await unfitTile(user);
  const face = within(tile).getByRole('link');
  const why = within(tile).getByRole('button', { name: 'Why not a sample' });
  const more = within(tile).getByRole('button', { name: 'More for this sighting' });

  // Both after the face's link, outside it, in one line of their own (the tile's foot).
  expect(face).not.toContainElement(why);
  expect(face).not.toContainElement(more);
  const foot = more.closest('li > span');
  expect(foot).not.toBeNull();
  expect(foot).toContainElement(why);
  expect(
    face.compareDocumentPosition(foot as Node) & Node.DOCUMENT_POSITION_FOLLOWING,
  ).toBeTruthy();

  await user.click(more);

  // A popover anchored there, never a sheet.
  const menu = await screen.findByRole('menu', { name: 'More for this sighting' });
  expect(foot).toContainElement(menu);
  expect(screen.queryByRole('dialog', { name: 'More for this sighting' })).toBeNull();
});

test('on Seen N times a Not whose sample removal fails takes the tile off at once and says so under the title', async () => {
  const api = await box();
  vi.spyOn(api, 'removeFaceSample').mockRejectedValue(
    new ApiError({ type: 'about:blank', title: 'The disk is full', status: 500 }),
  );
  const user = renderFaces(api);
  await openPerson(user, 'Person A');
  const { seen, fit } = await seenLists('Person A');
  const [tile] = within(fit).getAllByRole('listitem');

  await command(user, tile as HTMLElement, 'Not Person A');
  const dialog = await screen.findByRole('dialog', { name: 'Not Person A' });
  await user.click(within(dialog).getByRole('checkbox', { name: 'Remove that sample too' }));
  await user.click(within(dialog).getByRole('button', { name: 'Not Person A' }));

  // The tile has left (it names Person A no more); what did not take is said under the title.
  await waitFor(() => {
    expect(within(seen).queryByRole('list', { name: 'Can be a sample' })).toBeNull();
  });
  expect(screen.queryByRole('dialog', { name: 'Not Person A' })).toBeNull();
  const note = within(seen).getByRole('alert');
  expect(note).toHaveTextContent('Not Person A is done, but that sample was not removed.');
  expect(note).toHaveTextContent('The disk is full');
});

test('Move to… on a wide screen opens Identify beside the row, and it stays open', async () => {
  stubViewportWidth(1440);
  const api = await box();
  const user = renderFaces(api, 'sightings');
  const row = await within(await sightingsList()).findByTestId('sighting-face-1');

  await command(user, row, 'Move to…');

  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  expect(await within(dialog).findByRole('option', { name: 'Person B' })).toBeInTheDocument();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(screen.getByRole('dialog', { name: 'Identify' })).toBeInTheDocument();
});

test('Move to… opens Identify and moves the sighting through Add to X?', async () => {
  const api = await box();
  const moving = vi.spyOn(api, 'moveFaceSighting');
  const user = renderFaces(api);
  await openPerson(user, 'Person A');
  const { fit } = await seenLists('Person A');
  const [tile] = within(fit).getAllByRole('listitem');

  await command(user, tile as HTMLElement, 'Move to…');
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  // The person it is taken off is not offered.
  expect(within(dialog).queryByRole('option', { name: 'Person A' })).toBeNull();
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  expect(within(dialog).getByText('Add to Person B?')).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(moving).toHaveBeenCalledWith('face-1', { from: 'person-a', identityId: 'person-b' });
  });
  // Its list had only this face: it goes with it.
  await waitFor(() => {
    expect(screen.queryByRole('list', { name: 'Can be a sample' })).toBeNull();
  });
});

test("Move to… of a face that is the person's own sample says it leaves their samples too", async () => {
  const api = await box();
  await api.addFaceSample('person-a', { sightingId: 'face-1' });
  const user = renderFaces(api, 'sightings');
  const row = await within(await sightingsList()).findByTestId('sighting-face-1');

  await command(user, row, 'Move to…');
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));

  expect(within(dialog).getByText('Add to Person B?')).toBeInTheDocument();
  expect(within(dialog).getByText("Also removes it from Person A's samples")).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Identify' })).toBeNull();
  });
  const people = await api.listFaceIdentities();
  const a = people.find((one) => one.id === 'person-a');
  expect(a?.sampleCount).toBe(1);
});

test('Move to… of a face that is not their sample says nothing of their samples', async () => {
  const api = await box();
  const user = renderFaces(api, 'sightings');
  const row = await within(await sightingsList()).findByTestId('sighting-face-1');

  await command(user, row, 'Move to…');
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));

  expect(within(dialog).getByText('Add to Person B?')).toBeInTheDocument();
  expect(within(dialog).queryByText(/Also removes it/)).toBeNull();
});

test('Recent sightings offers Not and Move on a named row, and shows the sample it matched', async () => {
  const api = await box();
  const notPerson = vi.spyOn(api, 'notFaceSighting');
  const user = renderFaces(api, 'sightings');
  const list = await sightingsList();
  const row = await within(list).findByTestId('sighting-face-1');
  expect(within(row).getByRole('img', { name: /Matched sample/ })).toBeInTheDocument();
  // An old row, named before the sample was kept with the decision, shows none.
  const old = await within(list).findByTestId('sighting-face-4');
  expect(within(old).queryByRole('img', { name: /Matched sample/ })).toBeNull();

  await command(user, row, 'Not Person A');
  const dialog = await screen.findByRole('dialog', { name: 'Not Person A' });
  await user.click(within(dialog).getByRole('button', { name: 'Not Person A' }));

  await waitFor(() => {
    expect(notPerson).toHaveBeenCalledWith('face-1', { identityId: 'person-a' });
  });
  await waitFor(() => {
    expect(within(list).getByTestId('sighting-face-1')).toHaveTextContent('Unknown');
  });
});

test('a face split off from a person asks once before it is added to them', async () => {
  const api = await box();
  let asked = 0;
  const splitting: ApiClient = {
    ...api,
    addFaceSample: async (identityId, request) => {
      if (request.confirmSplit !== true) {
        asked++;
        throw new ApiError({
          type: 'urn:bullseye:problem:face-split-from',
          title: 'This face was split off from this person earlier',
          status: 409,
          splitFrom: { id: identityId, name: 'Person B' },
        });
      }
      return api.addFaceSample(identityId, request);
    },
  };
  const adding = vi.spyOn(splitting, 'addFaceSample');
  const user = renderFaces(splitting, 'sightings');
  const row = await within(await sightingsList()).findByTestId('sighting-face-3');
  await user.click(within(row).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  expect(
    await within(dialog).findByText('Split off from Person B earlier; add anyway?'),
  ).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add anyway' }));

  await waitFor(() => {
    expect(adding).toHaveBeenLastCalledWith('person-b', {
      sightingId: 'face-3',
      confirmSplit: true,
    });
  });
  expect(asked).toBe(1);
});

test('an add to a person the face was said not to be asks first, also when another tab said it', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api, 'sightings');
  const list = await sightingsList();
  const row = await within(list).findByTestId('sighting-face-3');
  // Another tab says Not Person A; this one still shows the row as it was.
  await api.notFaceSighting('face-3', { identityId: 'person-a' });

  await user.click(within(row).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person A' }));
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  expect(
    await within(dialog).findByText('You said this is not Person A. Add anyway?'),
  ).toBeInTheDocument();
  expect(adding).toHaveBeenCalledTimes(1);
  await user.click(within(dialog).getByRole('button', { name: 'Add anyway' }));

  await waitFor(() => {
    expect(adding).toHaveBeenLastCalledWith('person-a', {
      sightingId: 'face-3',
      confirmNotPerson: true,
    });
  });
  await waitFor(() => {
    expect(within(list).getByTestId('sighting-face-3')).toHaveTextContent('Person A');
  });
});

test("a tile's Add as sample asks first when another tab said the face is not the person", async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api);
  await openPerson(user, 'Person A');
  const { fit } = await seenLists('Person A');
  const [tile] = within(fit).getAllByRole('listitem');
  await api.notFaceSighting('face-1', { identityId: 'person-a' });

  await user.click(within(tile as HTMLElement).getByRole('button', { name: 'Add as sample' }));

  const dialog = await screen.findByRole('dialog', { name: 'Add as sample' });
  expect(
    within(dialog).getByText('You said this is not Person A. Add anyway?'),
  ).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add anyway' }));
  await waitFor(() => {
    expect(adding).toHaveBeenLastCalledWith('person-a', {
      sightingId: 'face-1',
      confirmNotPerson: true,
    });
  });
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Add as sample' })).toBeNull();
  });
});

test("a group's sighting offers Move to…, which takes it out of the panel in place", async () => {
  const api = await box();
  const moving = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api, 'unknown');
  const grid = await screen.findByRole('list', { name: 'Unknown faces' });
  const [tile] = within(grid).getAllByRole('listitem');
  await user.click(within(tile as HTMLElement).getAllByRole('button')[0] as HTMLElement);
  const panel = await screen.findByRole('dialog', { name: /sightings$/ });
  const rows = await within(panel).findAllByRole('listitem');
  const before = rows.length;

  await command(user, rows[1] as HTMLElement, 'Move to…');
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(moving).toHaveBeenCalledTimes(1);
  });
  await waitFor(() => {
    expect(within(panel).getAllByRole('listitem')).toHaveLength(before - 1);
  });
});
