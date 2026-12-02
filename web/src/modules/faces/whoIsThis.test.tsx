import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PROBLEM_FACE_GROUP_LINKED, PROBLEM_VALIDATION } from '../../api/types';
import type { Area } from '../../screens/areas';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { Faces } from './Faces';
import manifest from './manifest.json';

/*
 * The one "Identify" picker, at 375 px against the mock (made-up people
 * "Person A" and "Person B"): on a face or a group of unknown faces it searches the people, offers
 * the one the face looks like first, then everyone, then a new person by the name typed. It keeps
 * the server's rules: a face that names someone else asks first, and a new person is made as one.
 */

const NOW = Date.now();

beforeEach(() => {
  stubViewportWidth(375);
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

/** Opens the picker from the face or group `where` holds. */
async function whoIs(user: User, where: HTMLElement) {
  await user.click(within(where).getByRole('button', { name: 'Identify' }));
  return screen.findByRole('dialog', { name: 'Identify' });
}

/** Picks someone enrolled: their row, then Add in the short confirm that names them. */
async function pick(user: User, dialog: HTMLElement, name: string) {
  await user.click(await within(dialog).findByRole('option', { name }));
  expect(await within(dialog).findByText(`Add to ${name}?`)).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
}

/** Picks the new person row: no confirm. */
async function pickNew(user: User, dialog: HTMLElement, name: string) {
  await user.click(await within(dialog).findByRole('option', { name }));
}

/** An option's name: its aria-label, the person's name alone (the avatar says nothing). */
const nameOf = (option: HTMLElement) => option.getAttribute('aria-label');

const firstGroup = async () =>
  within(await screen.findByRole('list', { name: 'Unknown faces' })).getAllByRole(
    'listitem',
  )[0] as HTMLElement;

test('a sighting is added to the person picked and the picker closes on success', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api, 'sightings');
  const row = await screen.findByTestId('sighting-face-3');

  const dialog = await whoIs(user, row);
  await pick(user, dialog, 'Person B');

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).toHaveBeenCalledTimes(1);
  expect(adding).toHaveBeenCalledWith('person-b', { sightingId: 'face-3' });
  expect((await api.getFaceIdentity('person-b')).samples).toHaveLength(2);
});

test('a named face moves to anyone but its person, and a suggestion is never a Looks like', async () => {
  const api = await box();
  const user = renderFaces(api, 'sightings');
  const row = await screen.findByTestId('sighting-face-1');

  // A named face offers Move to… in its "⋯", never Identify: the person it names is not offered.
  expect(within(row).queryByRole('button', { name: 'Identify' })).toBeNull();
  await user.click(within(row).getByRole('button', { name: 'More for this sighting' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Move to…' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  const people = await within(dialog).findByRole('group', { name: 'People' });
  expect(within(people).getAllByRole('option').map(nameOf)).toEqual(['Person B']);
  expect(within(dialog).queryByRole('group', { name: 'Looks like' })).toBeNull();
  // A suggestion is never a link: a face that only might be someone offers no Looks like.
  await user.keyboard('{Escape}');
  const suggested = await screen.findByTestId('sighting-face-2');
  const again = await whoIs(user, suggested);
  await within(again).findByRole('group', { name: 'People' });
  expect(within(again).queryByRole('group', { name: 'Looks like' })).toBeNull();
});

test('a face that names someone else asks first, then adds to them or to the person picked', async () => {
  const api = await box();
  const asked: { id: string; resolve: string | undefined }[] = [];
  const linking: ApiClient = {
    ...api,
    addFaceSample: async (identityId, request) => {
      asked.push({ id: identityId, resolve: request.resolve });
      if (identityId !== 'person-a' && request.resolve === undefined) {
        throw new ApiError({
          type: PROBLEM_FACE_GROUP_LINKED,
          title: 'This face looks like someone already enrolled',
          status: 409,
          linkedPerson: { id: 'person-a', name: 'Person A' },
        });
      }
      return api.addFaceSample(identityId, request);
    },
  };
  const user = renderFaces(linking, 'sightings');
  const row = await screen.findByTestId('sighting-face-3');

  const dialog = await whoIs(user, row);
  await pick(user, dialog, 'Person B');

  expect(await within(dialog).findByText('This looks like Person A')).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Add to Person A' })).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add to Person B anyway' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(asked).toEqual([
    { id: 'person-b', resolve: undefined },
    { id: 'person-b', resolve: 'addAnyway' },
  ]);
});

test('a group of unknown faces is added to the person picked', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceGroupToPerson');
  const user = renderFaces(api, 'unknown');

  const dialog = await whoIs(user, await firstGroup());
  await pick(user, dialog, 'Person B');

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).toHaveBeenCalledWith('group-1', { identityId: 'person-b' });
  // Named once, the group goes; the other groups stay.
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: /^6 sightings/ })).toBeNull();
  });
});

test('a group that looks like someone offers them first and adds to them as the person picked', async () => {
  // PR 532 review: the group's link is the person it looks like; picking them adds to them, the
  // same call as any person picked, so the server's agreement rules stay its own.
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceGroupToPerson');
  const naming = vi.spyOn(api, 'nameFaceGroup');
  const linked: ApiClient = {
    ...api,
    listUnknownFaceGroups: async () => {
      const found = await api.listUnknownFaceGroups();
      return {
        ...found,
        items: found.items.map((group) => ({
          ...group,
          linkedPerson: { id: 'person-a', name: 'Person A' },
        })),
      };
    },
  };
  const user = renderFaces(linked, 'unknown');

  const dialog = await whoIs(user, await firstGroup());
  const looks = await within(dialog).findByRole('group', { name: 'Looks like' });
  await user.click(within(looks).getByRole('option', { name: 'Person A' }));
  await user.click(await within(dialog).findByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).toHaveBeenCalledWith('group-1', { identityId: 'person-a' });
  expect(naming).not.toHaveBeenCalled();
});

test("a group with no face fit to enrol says so in the picker, in Bullseye's words", async () => {
  // The refusal was only "The request cannot be used as it is".
  const api = await box();
  const refusing: ApiClient = {
    ...api,
    addFaceGroupToPerson: () =>
      Promise.reject(
        new ApiError({
          type: PROBLEM_VALIDATION,
          title: 'The request cannot be used as it is',
          status: 422,
          errors: [
            {
              path: 'id',
              message:
                'No face of this group is at least 80 pixels high and sharp and frontal enough to add.',
            },
          ],
        }),
      ),
  };
  const user = renderFaces(refusing, 'unknown');
  const dialog = await whoIs(user, await firstGroup());
  await pick(user, dialog, 'Person B');

  expect(
    await within(dialog).findByText(/No face of this group is at least 80 pixels/),
  ).toBeInTheDocument();
  expect(screen.getByRole('dialog', { name: 'Identify' })).toBeInTheDocument();
});

test('a group of unknown faces is made a new person by the name typed, and Enter picks it', async () => {
  // The last row makes a new person from the words typed.
  const api = await box();
  const naming = vi.spyOn(api, 'nameFaceGroup');
  const adding = vi.spyOn(api, 'addFaceGroupToPerson');
  const user = renderFaces(api, 'unknown');

  const dialog = await whoIs(user, await firstGroup());
  const field = within(dialog).getByRole('combobox', { name: 'Name' });
  await waitFor(() => {
    expect(field).toHaveFocus();
  });
  await user.type(field, 'Person C');
  expect(within(dialog).getAllByRole('option').map(nameOf)).toEqual(['New person: Person C']);
  await user.keyboard('{Enter}');

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).not.toHaveBeenCalled();
  // Asked as a plain naming first: a group that looks like someone is asked about (409).
  expect(naming).toHaveBeenCalledWith('group-1', { name: 'Person C', listIds: [] });
  expect((await api.listFaceIdentities()).map((one) => one.name)).toContain('Person C');
});

test('typing filters the people, and the new person comes last', async () => {
  const api = await box();
  const user = renderFaces(api, 'sightings');
  const dialog = await whoIs(user, await screen.findByTestId('sighting-face-3'));
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'b');
  expect(within(dialog).getAllByRole('option').map(nameOf)).toEqual(['Person B', 'New person: b']);
  // Words that are no one's whole name highlight the new person, the row Enter picks.
  expect(within(dialog).getByRole('option', { name: 'New person: b' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  await user.keyboard('{ArrowUp}');
  expect(within(dialog).getByRole('option', { name: 'Person B' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
});

test("a name that only starts someone else's makes a new person on Enter, never adds to them", async () => {
  // PR 546 review: "Person" typed while "Person A" exists must not add the face to Person A.
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const naming = vi.spyOn(api, 'addFaceToList');
  const user = renderFaces(api, 'sightings');
  const dialog = await whoIs(user, await screen.findByTestId('sighting-face-3'));
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'Person');
  expect(within(dialog).getByRole('option', { name: 'New person: Person' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  await user.keyboard('{Enter}');

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).not.toHaveBeenCalled();
  expect(naming.mock.calls[0]?.[1]).toMatchObject({ name: 'Person' });
});

test('a whole name, in any case, highlights that person, and Enter asks before adding', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api, 'sightings');
  const dialog = await whoIs(user, await screen.findByTestId('sighting-face-3'));
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'person b');
  expect(within(dialog).getByRole('option', { name: 'Person B' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  await user.keyboard('{Enter}');

  // One short confirm in place: nothing is sent until Add.
  expect(await within(dialog).findByText('Add to Person B?')).toBeInTheDocument();
  expect(adding).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Back' }));
  expect(within(dialog).getByRole('combobox', { name: 'Name' })).toHaveValue('person b');
  expect(adding).not.toHaveBeenCalled();

  await user.keyboard('{Enter}');
  await user.click(await within(dialog).findByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).toHaveBeenCalledWith('person-b', { sightingId: 'face-3' });
});

test('a sighting is made a new person from the picker', async () => {
  const api = await box();
  const naming = vi.spyOn(api, 'addFaceToList');
  const user = renderFaces(api, 'sightings');
  const row = await screen.findByTestId('sighting-face-3');

  const dialog = await whoIs(user, row);
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'Person C');
  await pickNew(user, dialog, 'New person: Person C');

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(naming).toHaveBeenCalledWith('face-3', { name: 'Person C', listIds: [] });
});

test('a picker that cannot read the people says so, with Try again', async () => {
  const api = await box();
  const refusing: ApiClient = {
    ...api,
    listFaceIdentities: () => Promise.reject(new Error('The people could not be read')),
  };
  const user = renderFaces(refusing, 'unknown');
  const dialog = await whoIs(user, await firstGroup());
  expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
  expect(within(dialog).queryByRole('option')).toBeNull();
});

test('a group offers one Identify, never the two old dialogs', async () => {
  const api = await box();
  renderFaces(api, 'unknown');
  const group = await firstGroup();
  expect(within(group).getByRole('button', { name: 'Identify' })).toBeInTheDocument();
  expect(within(group).queryByRole('button', { name: 'Name this person' })).toBeNull();
  expect(within(group).queryByRole('button', { name: 'Add to person' })).toBeNull();
});

/** A naming that Bullseye answers 409 for, linked to Person A, until it is told what to do. */
function linkedNaming(
  api: ApiClient,
  asked: (string | undefined)[],
  confirmed: (string | undefined)[],
) {
  return {
    ...api,
    nameFaceGroup: async (groupId, request) => {
      asked.push(request.resolve);
      if (request.resolve !== undefined) confirmed.push(request.identityId);
      if (request.resolve === undefined) {
        throw new ApiError({
          type: PROBLEM_FACE_GROUP_LINKED,
          title: 'This group looks like someone already enrolled',
          status: 409,
          linkedPerson: { id: 'person-a', name: 'Person A' },
        });
      }
      if (request.resolve === 'addToExisting') {
        return { ...(await api.getFaceIdentity('person-a')), enrolled: 3, leftOut: 0 };
      }
      return api.nameFaceGroup(groupId, request);
    },
  } satisfies ApiClient;
}

test('naming a group that looks like someone asks to add to them or make a new person', async () => {
  // PR 469, kept through the picker (PR 546 review): never named silently either way.
  const api = await box();
  const asked: (string | undefined)[] = [];
  const confirmed: (string | undefined)[] = [];
  const user = renderFaces(linkedNaming(api, asked, confirmed), 'unknown');
  const dialog = await whoIs(user, await firstGroup());
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'Person C');
  await user.keyboard('{Enter}');

  expect(await within(dialog).findByText('This looks like Person A')).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Make a new person' })).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add to Person A' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(asked).toEqual([undefined, 'addToExisting']);
  // PR 532 review: the person confirmed goes with the answer, so a link that moved asks again.
  expect(confirmed).toEqual(['person-a']);
});

test('naming a group that looks like someone makes a new person when asked to', async () => {
  const api = await box();
  const asked: (string | undefined)[] = [];
  const user = renderFaces(linkedNaming(api, asked, []), 'unknown');
  const dialog = await whoIs(user, await firstGroup());
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'Person C');
  await user.keyboard('{Enter}');
  await user.click(await within(dialog).findByRole('button', { name: 'Make a new person' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(asked).toEqual([undefined, 'newPerson']);
  expect((await api.listFaceIdentities()).map((one) => one.name)).toContain('Person C');
});

test('a face that names someone asks before it is made a new person', async () => {
  const api = await box();
  const asked: { resolve: string | undefined; identityId: string | undefined }[] = [];
  const linking: ApiClient = {
    ...api,
    addFaceToList: async (sightingId, request) => {
      asked.push({ resolve: request.resolve, identityId: request.identityId });
      if (request.resolve === undefined) {
        throw new ApiError({
          type: PROBLEM_FACE_GROUP_LINKED,
          title: 'This face looks like someone already enrolled',
          status: 409,
          linkedPerson: { id: 'person-a', name: 'Person A' },
        });
      }
      // As Bullseye would for a face linked to Person A: added to them.
      await api.addFaceSample('person-a', { sightingId });
      return api.getFaceIdentity('person-a');
    },
  };
  const user = renderFaces(linking, 'sightings');
  const dialog = await whoIs(user, await screen.findByTestId('sighting-face-3'));
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'Person C');
  await user.keyboard('{Enter}');
  await user.click(await within(dialog).findByRole('button', { name: 'Add to Person A' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(asked).toEqual([
    { resolve: undefined, identityId: undefined },
    { resolve: 'addToExisting', identityId: 'person-a' },
  ]);
});

test('adding a group to the person it looks like says why Bullseye refused, in its words', async () => {
  // Add to Person A failed with only "The request cannot be used as it is".
  const api = await box();
  const refusing: ApiClient = {
    ...api,
    nameFaceGroup: async (_groupId, request) => {
      await Promise.resolve();
      if (request.resolve === undefined) {
        throw new ApiError({
          type: PROBLEM_FACE_GROUP_LINKED,
          title: 'This group looks like someone already enrolled',
          status: 409,
          linkedPerson: { id: 'person-a', name: 'Person A' },
        });
      }
      throw new ApiError({
        type: PROBLEM_VALIDATION,
        title: 'The request cannot be used as it is',
        status: 422,
        errors: [
          {
            path: 'id',
            message:
              'No face of this group is at least 80 pixels high and sharp and frontal enough to enrol.',
          },
        ],
      });
    },
  };
  const user = renderFaces(refusing, 'unknown');
  const dialog = await whoIs(user, await firstGroup());
  await user.type(within(dialog).getByRole('combobox', { name: 'Name' }), 'Person C');
  await user.keyboard('{Enter}');
  await user.click(await within(dialog).findByRole('button', { name: 'Add to Person A' }));

  await waitFor(() => {
    expect(
      within(dialog).getByRole('button', { name: 'Add to Person A' }),
    ).toHaveAccessibleDescription(/No face of this group is at least 80 pixels/);
  });
});
