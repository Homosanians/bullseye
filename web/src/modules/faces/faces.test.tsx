import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { PROBLEM_FACE_GROUP_LINKED, PROBLEM_VALIDATION } from '../../api/types';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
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
 * The Faces screen's People and Lists tabs, at 375 px (a phone), against the mock,
 * whose people are made up ("Person A" on "Staff", "Person B"). The screen is an area now that the
 * manifest no longer marks faces "Coming later" (lifted 2026-11-28; a module's
 * screens still exist only while it is on).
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

test('a list takes a person and lets them go, and the person stays enrolled', async () => {
  const api = await box();
  const user = renderFaces(api, 'lists');
  const card = await cardOf('Staff');

  await user.click(await within(card).findByRole('button', { name: 'Add a person' }));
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
  // A new list follows the setting: nothing of its own to say.
  expect(within(card).queryByText(/^Break between pushes/)).toBeNull();

  await user.click(within(card).getByRole('button', { name: 'More for Staff' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Change break' }));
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

test('a face that may not be a sample offers no add in Recent sightings, and says why', async () => {
  const api = await box();
  renderFaces(api, 'sightings');
  // face-4: 70 px, under the 80 px sample floor, named Person A; face-3: 110 px, unknown.
  const small = await sightingOf('face-4');
  const large = await sightingOf('face-3');

  // A named face offers Not and Move in its "⋯", never Identify; the row says why it cannot be a
  // sample, as an unnamed one does, and Move's adds are off for the same reason.
  expect(within(small).queryByRole('button', { name: 'Identify' })).toBeNull();
  expect(within(small).getByText('Too small: 70 px, needs 80')).toBeInTheDocument();
  expect(within(small).getByRole('button', { name: 'More for this sighting' })).toBeEnabled();
  expect(within(large).getByRole('button', { name: 'Identify' })).toBeEnabled();
  expect(within(large).queryByText(/Too small/)).toBeNull();
});

test('a face that asks first and is then refused as a sample says the real cause, never a generic error', async () => {
  // A race: the face was fit when listed, then Bullseye answers that it looks like Person A (409)
  // and, once answered, that it may not be a sample (422), in its own words.
  const api = await box();
  const reason = 'This face is 70 pixels high; a sample needs at least 80.';
  const refusing: ApiClient = {
    ...api,
    addFaceSample: async (_identityId, request) => {
      await Promise.resolve();
      if (request.resolve === undefined) {
        throw new ApiError({
          type: PROBLEM_FACE_GROUP_LINKED,
          title: 'This face looks like someone already enrolled',
          status: 409,
          linkedPerson: { id: 'person-a', name: 'Person A' },
        });
      }
      throw new ApiError({
        type: PROBLEM_VALIDATION,
        title: 'Some fields are not valid',
        status: 422,
        errors: [{ path: 'sightingId', message: reason }],
      });
    },
  };
  const user = renderFaces(refusing, 'sightings');
  const row = await sightingOf('face-3');
  await user.click(within(row).getByRole('button', { name: /who is this|identify/i }));
  const dialog = await screen.findByRole('dialog');
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  const anyway = await within(dialog).findByRole('button', { name: 'Add to Person B anyway' });

  await user.click(anyway);

  await waitFor(() => {
    expect(anyway).toHaveAccessibleDescription(new RegExp(reason.replace('.', '\\.')));
  });
  expect(within(dialog).queryByText(/Some fields are not valid/)).toBeNull();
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

test('an unclear face is listed as Face unclear, names no one and offers nothing, its quality kept off the row', async () => {
  // Names on hats and the backs of heads. Bullseye marks such a face unclear; a
  // name it still carries (stored before the floor) is never drawn, nor is a suggestion.
  const api = await box();
  const unclear: ApiClient = {
    ...api,
    listFaceSightings: async (query) => {
      const page = await api.listFaceSightings(query);
      return {
        ...page,
        items: page.items.map((one) =>
          one.id === 'face-1' ? { ...one, quality: 0.06, unclear: 'turned' as const } : one,
        ),
      };
    },
  };
  renderFaces(unclear, 'sightings');
  const row = await sightingOf('face-1');

  expect(within(row).getByText('Face unclear')).toBeInTheDocument();
  expect(within(row).queryByText(/Person A/)).toBeNull();
  expect(within(row).queryByText(/%/)).toBeNull();
  expect(within(row).queryByText('Staff')).toBeNull();
  expect(within(row).queryByRole('button')).toBeNull();
  expect(within(row).queryByText(/0\.06|turned/)).toBeNull();
});

test('a sighting whose face is no longer kept says so, never that it is unclear', async () => {
  // PR 552 review: a face Bullseye no longer keeps has no quality to judge; it names no one either.
  const api = await box();
  const gone: ApiClient = {
    ...api,
    listFaceSightings: async (query) => {
      const page = await api.listFaceSightings(query);
      return {
        ...page,
        items: page.items.map((one) =>
          one.id === 'face-1' ? { ...one, quality: null, unclear: 'gone' as const } : one,
        ),
      };
    },
  };
  renderFaces(gone, 'sightings');
  const row = await sightingOf('face-1');

  expect(within(row).getByText('Face not kept')).toBeInTheDocument();
  expect(within(row).queryByText('Face unclear')).toBeNull();
  expect(within(row).queryByText(/Person A/)).toBeNull();
  expect(within(row).queryByRole('button')).toBeNull();
});

test('a group that looks like someone says so when it is opened', async () => {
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
  const user = renderFaces(linked, 'unknown');
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });
  const [tile] = within(groups).getAllByRole('listitem');
  if (!tile) throw new Error('no group drawn');
  await user.click(within(tile).getByRole('button', { name: /sightings/ }));
  const opened = await screen.findByRole('dialog', { name: /sightings/ });
  expect(within(opened).getByText('Looks like Person A')).toBeInTheDocument();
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

test('faces at view shows the lists without a change', async () => {
  // The faces feature at view reads; manage changes. Bullseye refuses the rest.
  const api = await box();
  const viewer = {
    ...ADMIN_ME,
    isAdmin: false,
    level: 'viewOnly',
    features: { faces: 'view' },
  } as const;
  // The People tab at view: people.test.tsx.
  await api.createFaceList({ name: 'Family' });
  renderFaces(api, 'lists', viewer);
  const list = await cardOf('Staff');
  expect(within(list).queryByRole('button', { name: /Add a person/ })).toBeNull();
  expect(within(list).queryByRole('button', { name: /^Remove/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /New list/ })).toBeNull();
  // Following the list is mine, not a change to it.
  const family = await cardOf('Family');
  expect(await within(family).findByRole('switch', { name: 'Notify me' })).toBeEnabled();
  cleanup();

  // Unknown faces are shown, but only a manager names one.
  renderFaces(api, 'unknown', viewer);
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });
  expect(within(groups).getAllByRole('button', { name: /sightings/ }).length).toBeGreaterThan(0);
  expect(screen.queryByRole('button', { name: 'Identify' })).toBeNull();
});
