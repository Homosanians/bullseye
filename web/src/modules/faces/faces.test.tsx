import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PROBLEM_FACE_GROUP_LINKED, PROBLEM_VALIDATION } from '../../api/types';
import { leadInOf, playFromMs } from '../../events/playFrom';
import { AREAS, type Area } from '../../screens/areas';
import { liveHref } from '../../screens/liveAddress';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { COMING_LATER } from '../comingLater';
import { Faces } from './Faces';
import manifest from './manifest.json';
import { SCREENS } from './screens';

/*
 * 1h Task 7: the Faces screen's People and Lists tabs, at 375 px (a phone), against the mock,
 * whose people are made up ("Person A" on "Staff", "Person B"). The screen is an area now that the
 * manifest no longer marks faces "Coming later" (lifted 2026-11-28; a project decision still hides a module
 * that is).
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

function renderFaces(api: ApiClient, path = '', me = ADMIN_ME) {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <Faces area={AREA} path={path} />
      </AsAdmin>
    </ApiContext>,
  );
  return user;
}

const cardOf = async (name: string) =>
  (await screen.findByRole('heading', { name })).closest(
    'section, article, div[class]',
  ) as HTMLElement;

test('the faces screen is an area now that face recognition is no longer coming later', () => {
  expect(COMING_LATER.has('faces')).toBe(false);
  expect(Object.keys(SCREENS)).toEqual(['faces']);
  expect(AREAS.some((area) => area.id === 'faces')).toBe(true);
});

test('deleting a person asks for confirmation and names what goes', async () => {
  const api = await box();
  const user = renderFaces(api);
  const card = await cardOf('Person A');

  await user.click(within(card).getByRole('button', { name: 'Delete' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete Person A' });

  // It names the samples, the lists and the sightings' faces that go (named or suggested), and what stays.
  expect(dialog).toHaveTextContent(/their 1 sample/);
  expect(dialog).toHaveTextContent(/every list/);
  expect(dialog).toHaveTextContent(/every sighting that named or suggested them/);
  expect(dialog).toHaveTextContent(
    /The recordings and the events stay, with no name or face picture/,
  );
  await user.click(within(dialog).getByRole('button', { name: 'Delete' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  await waitFor(async () => {
    expect((await api.listFaceIdentities()).map((one) => one.name)).toEqual(['Person B']);
  });
  await waitFor(() => {
    expect(screen.queryByRole('heading', { name: 'Person A' })).toBeNull();
  });
});

test('merging a person names both, says what happens and closes on success', async () => {
  // 1h Task 16b: Person B (one sample, on no list) is merged into Person A and goes.
  const api = await box();
  const user = renderFaces(api);
  const card = await cardOf('Person B');

  await user.click(within(card).getByRole('button', { name: 'Merge into…' }));
  const dialog = await screen.findByRole('dialog', { name: 'Merge Person B into…' });

  // The other people, told apart by their samples; then both named and what happens.
  const picker = within(dialog).getByRole('combobox', { name: 'Person' });
  expect(picker).toHaveTextContent('Person A, 1 sample');
  await user.click(picker);
  expect(screen.getAllByRole('option').map((one) => one.textContent)).toEqual([
    'Person A, 1 sample',
  ]);
  await user.click(screen.getByRole('option', { name: 'Person A, 1 sample' }));
  expect(dialog).toHaveTextContent(
    /Person B with 1 sample goes into Person A with 1 sample, who keeps their own name/,
  );
  // Two samples together drop none, so the dialog says nothing of dropping.
  expect(dialog).not.toHaveTextContent(/dropped/);
  expect(dialog).toHaveTextContent(/This cannot be undone/);
  await user.click(within(dialog).getByRole('button', { name: 'Merge' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  await waitFor(async () => {
    expect((await api.listFaceIdentities()).map((one) => one.name)).toEqual(['Person A']);
  });
  await waitFor(() => {
    expect(screen.queryByRole('heading', { name: 'Person B' })).toBeNull();
  });
});

test('a refused merge stays open with the refusal on Merge', async () => {
  const api = await box();
  const refusing: ApiClient = {
    ...api,
    mergeFaceIdentity: () =>
      Promise.reject(
        new ApiError({
          type: 'urn:bullseye:problem:forbidden',
          title: 'You may not merge them',
          status: 403,
        }),
      ),
  };
  const user = renderFaces(refusing);
  const card = await cardOf('Person B');

  await user.click(within(card).getByRole('button', { name: 'Merge into…' }));
  const dialog = await screen.findByRole('dialog', { name: 'Merge Person B into…' });
  await user.click(within(dialog).getByRole('button', { name: 'Merge' }));

  await waitFor(() => {
    expect(within(dialog).getByRole('button', { name: 'Merge' })).toHaveAttribute(
      'title',
      'You may not merge them',
    );
  });
  expect(within(dialog).getByRole('button', { name: 'Merge' })).toHaveAccessibleDescription(
    /You may not merge them/,
  );
  expect(screen.getByRole('dialog', { name: 'Merge Person B into…' })).toBeInTheDocument();
  expect((await api.listFaceIdentities()).map((one) => one.name)).toEqual(['Person A', 'Person B']);
});

test('a new person is made by name and the dialog closes on success', async () => {
  const api = await box();
  const user = renderFaces(api);
  await screen.findByRole('heading', { name: 'Person A' });

  await user.click(screen.getByRole('button', { name: 'New person' }));
  const dialog = await screen.findByRole('dialog', { name: 'New person' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Create' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(await screen.findByRole('heading', { name: 'Person C' })).toBeInTheDocument();
  // A person made by name has no sample yet, and says where one comes from.
  expect(within(await cardOf('Person C')).getByText('No samples yet')).toBeInTheDocument();
});

test('a list takes a person and lets them go, and the person stays enrolled', async () => {
  const api = await box();
  const user = renderFaces(api, 'lists');
  const card = await cardOf('Staff');

  await user.click(within(card).getByRole('button', { name: 'Add a person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add a person to Staff' });
  // Only the people not on it are offered.
  expect(within(dialog).getByRole('combobox', { name: 'Person' })).toHaveTextContent('Person B');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  const members = await within(card).findByRole('list', { name: 'On Staff' });
  await within(members).findByText('Person B');

  await user.click(within(members).getByRole('button', { name: 'Remove Person B from the list' }));

  await waitFor(() => {
    expect(within(members).queryByText('Person B')).toBeNull();
  });
  expect((await api.listFaceIdentities()).map((one) => one.name)).toContain('Person B');
});

test("a list's break between pushes is its own or Bullseye's setting, saved from its dialog", async () => {
  const api = await box();
  const user = renderFaces(api, 'lists');
  const card = await cardOf('Staff');
  // A new list follows the setting, and says so.
  expect(within(card).getByText("Break between pushes: Bullseye's setting")).toBeInTheDocument();

  await user.click(within(card).getByRole('button', { name: 'Change break' }));
  const dialog = await screen.findByRole('dialog', { name: 'Break between pushes for Staff' });
  await user.type(within(dialog).getByRole('spinbutton', { name: 'Break' }), '5');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));

  // Saved on the button: the dialog closes on success, and the card says the list's own break.
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(await within(card).findByText('Break between pushes: 5 min')).toBeInTheDocument();
  const staff = (await api.listFaceLists()).find((one) => one.name === 'Staff');
  expect(staff?.cooldownSeconds).toBe(300);
});

const sightingsList = () => screen.findByRole('list', { name: 'Recent sightings' });
const sightingOf = async (id: string) => {
  const list = await sightingsList();
  return within(list).findByTestId(`sighting-${id}`);
};

test('the screen has four tabs: people, lists, recent sightings and unknown faces', async () => {
  const api = await box();
  renderFaces(api);
  const tabs = await screen.findByRole('tablist', { name: 'Faces' });
  expect(
    within(tabs)
      .getAllByRole('tab')
      .map((tab) => tab.textContent),
  ).toEqual(['People', 'Lists', 'Recent sightings', 'Unknown faces']);
});

test('a sighting opens playback at its moment', async () => {
  const api = await box();
  renderFaces(api, 'sightings');
  const [named] = (await api.listFaceSightings()).items;
  if (!named) throw new Error('the mock has no sighting');

  const row = await sightingOf(named.id);
  const open = within(row).getByRole('link', { name: /Person A/ });
  expect(open).toHaveAttribute(
    'href',
    liveHref(named.camera, playFromMs(Date.parse(named.at), leadInOf(ADMIN_ME))),
  );
  // A name always says how it was made and how sure: the method, a whole percent and the word.
  expect(within(row).getByText('face 82%, likely')).toBeInTheDocument();
  expect(within(row).getByText(/^Gate, /)).toBeInTheDocument();
  expect(within(row).getByText('Staff')).toBeInTheDocument();
});

test('a suggestion is drawn as a suggestion, never as a name', async () => {
  const api = await box();
  renderFaces(api, 'sightings');
  const row = await sightingOf('face-2');

  // The middle tier suggested Person A: the name slot says Unknown, the suggestion is its own muted
  // line with its method and percent and no word.
  expect(within(row).getByText('Unknown')).toBeInTheDocument();
  expect(within(row).getByText('Might be Person A, face crops + body 47%')).toBeInTheDocument();
  expect(within(row).queryByText('Person A')).toBeNull();
  expect(within(row).queryByText(/likely|high/)).toBeNull();
  // An unknown face with no suggestion is Unknown, and claims nothing.
  const unknown = await sightingOf('face-3');
  expect(within(unknown).getByText('Unknown')).toBeInTheDocument();
  expect(within(unknown).queryByText(/%/)).toBeNull();
});

test('a name without its score and word, as a link-only crop, is never drawn as a name', async () => {
  // Small faces only link a track; they never name anyone. Should a sighting ever carry a person
  // without the score and word that named them, the screen shows it as Unknown.
  const api = await box();
  const linked: ApiClient = {
    ...api,
    listFaceSightings: async (query) => {
      const page = await api.listFaceSightings(query);
      return {
        ...page,
        items: page.items.map((one) =>
          one.id === 'face-1' ? { ...one, confidence: null, word: null } : one,
        ),
      };
    },
  };
  renderFaces(linked, 'sightings');
  const row = await sightingOf('face-1');
  expect(within(row).getByText('Unknown')).toBeInTheDocument();
  expect(within(row).queryByText(/Person A/)).toBeNull();
  expect(within(row).queryByText('Staff')).toBeNull();
});

test('naming an unknown group asks for a name and lists once', async () => {
  const api = await box();
  const naming = vi.spyOn(api, 'nameFaceGroup');
  const user = renderFaces(api, 'unknown');
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });
  const [group] = within(groups).getAllByRole('listitem');
  if (!group) throw new Error('no group drawn');
  expect(group).toHaveTextContent('Seen 3 times');
  expect(group).toHaveTextContent('Gate');

  await user.click(within(group).getByRole('button', { name: 'Name this person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Name this person' });
  // A name is asked first.
  await user.click(within(dialog).getByRole('button', { name: 'Name' }));
  expect(within(dialog).getByText('Give it a name.')).toBeInTheDocument();
  expect(naming).not.toHaveBeenCalled();

  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('checkbox', { name: 'Staff' }));
  await user.click(within(dialog).getByRole('button', { name: 'Name' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(naming).toHaveBeenCalledTimes(1);
  expect(naming).toHaveBeenCalledWith('group-1', {
    name: 'Person C',
    listIds: ['face-list-staff'],
  });
  // Named once: the group is gone, and the person is on the list chosen.
  expect(await screen.findByText('No unknown faces')).toBeInTheDocument();
  const people = await api.listFaceIdentities();
  expect(people.find((one) => one.name === 'Person C')?.lists.map((list) => list.name)).toEqual([
    'Staff',
  ]);
});

test('naming a group that looks like someone asks to add to them or make a new person', async () => {
  // PR 469 re-review: a group linked to a person the manager is shown answers 409 with that person;
  // the dialog says so and the manager chooses, never silently.
  const api = await box();
  const asked: (string | undefined)[] = [];
  const confirmed: (string | undefined)[] = [];
  const linking: ApiClient = {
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
  };
  const user = renderFaces(linking, 'unknown');
  await user.click(await screen.findByRole('button', { name: 'Name this person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Name this person' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Name' }));

  expect(await within(dialog).findByText('This looks like Person A')).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Make a new person' })).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Add to Person A' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(asked).toEqual([undefined, 'addToExisting']);
  // PR 532 review: the person confirmed goes with the answer, so a link that moved meanwhile asks again.
  expect(confirmed).toEqual(['person-a']);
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
  await user.click(await screen.findByRole('button', { name: 'Name this person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Name this person' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Name' }));
  await user.click(await within(dialog).findByRole('button', { name: 'Add to Person A' }));

  expect(
    await within(dialog).findByText(/No face of this group is at least 80 pixels/),
  ).toBeInTheDocument();
});

test('a group that looks like someone says so on its card', async () => {
  // PR 532 review: the faces a naming left out come back as a group that looks like the person; the
  // card says so for as long as it is shown, never a status line after the naming.
  const api = await box();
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
  renderFaces(linked, 'unknown');
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });
  expect(within(groups).getByText('Looks like Person A')).toBeInTheDocument();
});

test('unknown faces cut short say they are the newest, and a whole list says nothing', async () => {
  const api = await box();
  renderFaces(api, 'unknown');
  await screen.findByRole('list', { name: 'Unknown faces' });
  expect(screen.queryByText('Showing the newest unknown faces')).toBeNull();
  cleanup();

  const cut: ApiClient = {
    ...api,
    listUnknownFaceGroups: async () => ({
      ...(await api.listUnknownFaceGroups()),
      truncated: true,
    }),
  };
  renderFaces(cut, 'unknown');
  expect(await screen.findByText('Showing the newest unknown faces')).toBeInTheDocument();
});

test('naming a group says so when the lists could not be read, never dropping them silently', async () => {
  const api = await box();
  const refusing: ApiClient = {
    ...api,
    listFaceLists: () => Promise.reject(new Error('The lists could not be read')),
  };
  const user = renderFaces(refusing, 'unknown');
  await user.click(await screen.findByRole('button', { name: 'Name this person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Name this person' });
  expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
  expect(within(dialog).queryByRole('checkbox')).toBeNull();
});

test('faces at view shows the people and the lists without a change', async () => {
  // The faces feature at view reads; manage changes. The box refuses the rest.
  const api = await box();
  const viewer = {
    ...ADMIN_ME,
    isAdmin: false,
    level: 'viewOnly',
    features: { faces: 'view' },
  } as const;
  renderFaces(api, '', viewer);
  const person = await cardOf('Person A');
  expect(within(person).queryByRole('button', { name: 'Rename' })).toBeNull();
  expect(within(person).queryByRole('button', { name: 'Delete' })).toBeNull();
  expect(screen.queryByRole('button', { name: /New person/ })).toBeNull();
  cleanup();

  renderFaces(api, 'lists', viewer);
  const list = await cardOf('Staff');
  expect(within(list).queryByRole('button', { name: /Add a person/ })).toBeNull();
  expect(within(list).queryByRole('button', { name: /^Remove/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /New list/ })).toBeNull();
  cleanup();

  // Unknown faces are shown, but only a manager names one.
  renderFaces(api, 'unknown', viewer);
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });
  expect(within(groups).getByText('Seen 3 times')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Name this person' })).toBeNull();
});
