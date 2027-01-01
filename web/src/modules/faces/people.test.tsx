import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PROBLEM_VALIDATION } from '../../api/types';
import { forgetFilters } from '../../filters/useFilters';
import type { Area } from '../../screens/areas';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { Faces } from './Faces';
import manifest from './manifest.json';

/*
 * The People tab, at 390 px against the mock (made-up people "Person A"
 * on "Staff" and "Person B"): a dense list of people, how often and when each was last seen; a
 * person opens on their own view with a back arrow: their face with Upload photo, the name renamed
 * in place, "…" with Merge into…, the last 24 hours, the samples, the lists they are in, and Delete,
 * Cancel and Save; then where they were seen.
 */

vi.mock('./photoPixels', () => ({
  photoPixels: () => Promise.resolve({ width: 4, height: 4, bgr: new Uint8Array(48) }),
}));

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

const VIEWER = {
  ...ADMIN_ME,
  isAdmin: false,
  level: 'viewOnly',
  features: { faces: 'view' },
} as const;

function renderFaces(api: ApiClient, me = ADMIN_ME) {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <Faces area={AREA} path="" />
      </AsAdmin>
    </ApiContext>,
  );
  return user;
}

type User = ReturnType<typeof userEvent.setup>;

const peopleList = () => screen.findByRole('list', { name: 'People' });

/** Opens a person from the list; their card is the region named for them. */
async function open(user: User, name: string) {
  const list = await peopleList();
  await user.click(within(list).getByRole('button', { name: new RegExp(`^${name}`) }));
  return screen.findByRole('region', { name });
}

async function pickPhoto(user: User, where: HTMLElement) {
  const input = where.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(10)], 'photo.jpg', { type: 'image/jpeg' }));
}

test('the list says how often each person was seen, and a person opens on their own view', async () => {
  const api = await box();
  const user = renderFaces(api);
  const list = await peopleList();
  const rowA = await within(list).findByRole('button', { name: /^Person A/ });
  // Person A is named by two faces of the mock; Person B by none.
  await waitFor(() => {
    expect(rowA).toHaveTextContent('2');
  });
  expect(within(list).getByRole('button', { name: /^Person B/ })).toHaveTextContent('0');

  const card = await open(user, 'Person A');
  // On a phone the card is its own view: the list goes, and the back arrow brings it again.
  expect(screen.queryByRole('list', { name: 'People' })).toBeNull();
  expect(within(card).getByText('Last 24 hours')).toBeInTheDocument();
  // The last 24 hours are 24 hourly bars (owner's mockup), the count of each hour.
  const day = await within(card).findByRole('img', { name: /^Last 24 hours: Seen once/ });
  expect(day.querySelectorAll('[data-bar]')).toHaveLength(24);
  expect(day.querySelectorAll('[data-bar]:not([data-zero])')).toHaveLength(1);
  expect(within(card).getByText('In lists: Staff')).toBeInTheDocument();
  expect(await screen.findByText('Seen 2 times')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'People' }));
  expect(await peopleList()).toBeInTheDocument();
});

test('the search finds people by name', async () => {
  const api = await box();
  const user = renderFaces(api);
  const list = await peopleList();
  await within(list).findByRole('button', { name: /^Person A/ });
  await user.type(screen.getByRole('searchbox', { name: 'Search people' }), 'b');
  expect(within(list).queryByRole('button', { name: /^Person A/ })).toBeNull();
  expect(within(list).getByRole('button', { name: /^Person B/ })).toBeInTheDocument();
});

test('Save is disabled until there is an edit, busy while saving, and the card closes on success', async () => {
  const api = await box();
  let answer: () => void = () => undefined;
  const saving = vi.fn();
  const slow: ApiClient = {
    ...api,
    saveFaceIdentity: (identityId, request) => {
      saving(identityId, request);
      return new Promise((resolve) => {
        answer = () => {
          resolve(api.saveFaceIdentity(identityId, request));
        };
      });
    },
  };
  const user = renderFaces(slow);
  const card = await open(user, 'Person B');
  const save = within(card).getByRole('button', { name: 'Save' });
  expect(save).toBeDisabled();

  const name = within(card).getByRole('textbox', { name: 'Name' });
  await user.clear(name);
  await user.type(name, 'Person C');
  expect(save).toBeEnabled();
  await user.click(save);
  expect(save).toHaveAttribute('aria-busy', 'true');
  expect(saving).toHaveBeenCalledWith('person-b', { name: 'Person C' });
  // It closes on the answer, so it takes nothing that would go with it.
  await user.type(name, ', later');
  expect(name).toHaveValue('Person C');
  answer();

  // Closed on success: back on the list, with the new name.
  const list = await peopleList();
  expect(await within(list).findByRole('button', { name: /^Person C/ })).toBeInTheDocument();
});

test('Cancel puts the name back and Save is disabled again', async () => {
  const api = await box();
  const user = renderFaces(api);
  const card = await open(user, 'Person B');
  const name = within(card).getByRole('textbox', { name: 'Name' });
  await user.type(name, ' 2');
  await user.click(within(card).getByRole('button', { name: 'Cancel' }));
  // On a phone Cancel also goes back to the list; open again: nothing was saved.
  const again = await open(user, 'Person B');
  expect(within(again).getByRole('textbox', { name: 'Name' })).toHaveValue('Person B');
  expect(within(again).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test("the lists are changed from the card's Change and saved with Save", async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceListMember');
  const user = renderFaces(api);
  const card = await open(user, 'Person B');
  expect(within(card).getByText('In lists: none')).toBeInTheDocument();

  await user.click(within(card).getByRole('button', { name: 'Change' }));
  await user.click(within(card).getByRole('checkbox', { name: 'Staff' }));
  await user.click(within(card).getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(adding).toHaveBeenCalledWith('face-list-staff', { identityId: 'person-b' });
  });
  expect(
    (await api.listFaceIdentities()).find((one) => one.id === 'person-b')?.lists.map((l) => l.name),
  ).toEqual(['Staff']);
});

test('deleting a person asks for confirmation and names what goes', async () => {
  const api = await box();
  const user = renderFaces(api);
  const card = await open(user, 'Person A');

  await user.click(within(card).getByRole('button', { name: 'Delete' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete Person A' });
  expect(dialog).toHaveTextContent(/their 1 sample/);
  expect(dialog).toHaveTextContent(
    /Any filter that names Person A stays, and finds nothing new for that name\./,
  );
  expect(dialog).toHaveTextContent(/every list/);
  expect(dialog).toHaveTextContent(/every sighting that named or suggested them/);
  expect(dialog).toHaveTextContent(
    /The recordings and the events stay, with no name or face picture/,
  );
  await user.click(within(dialog).getByRole('button', { name: 'Delete' }));

  await waitFor(async () => {
    expect((await api.listFaceIdentities()).map((one) => one.name)).toEqual(['Person B']);
  });
  const list = await peopleList();
  await waitFor(() => {
    expect(within(list).queryByRole('button', { name: /^Person A/ })).toBeNull();
  });
});

test('Merge into… is in the "…" menu, names both and closes on success', async () => {
  // Person B (one sample, on no list) is merged into Person A and goes.
  const api = await box();
  const user = renderFaces(api);
  const card = await open(user, 'Person B');

  await user.click(within(card).getByRole('button', { name: 'More' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Merge into…' }));
  const dialog = await screen.findByRole('dialog', { name: 'Merge Person B into…' });
  expect(within(dialog).getByRole('combobox', { name: 'Person' })).toHaveTextContent(
    'Person A, 1 sample',
  );
  expect(dialog).toHaveTextContent(
    /Person B with 1 sample goes into Person A with 1 sample, who keeps their own name/,
  );
  expect(dialog).not.toHaveTextContent(/dropped/);
  await user.click(within(dialog).getByRole('button', { name: 'Merge' }));

  await waitFor(async () => {
    expect((await api.listFaceIdentities()).map((one) => one.name)).toEqual(['Person A']);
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
  const card = await open(user, 'Person B');
  await user.click(within(card).getByRole('button', { name: 'More' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Merge into…' }));
  const dialog = await screen.findByRole('dialog', { name: 'Merge Person B into…' });
  await user.click(within(dialog).getByRole('button', { name: 'Merge' }));

  await waitFor(() => {
    expect(within(dialog).getByRole('button', { name: 'Merge' })).toHaveAttribute(
      'title',
      'You may not merge them',
    );
  });
  expect(screen.getByRole('dialog', { name: 'Merge Person B into…' })).toBeInTheDocument();
});

test('a new person is made by name and opens on their card', async () => {
  const api = await box();
  const user = renderFaces(api);
  await peopleList();

  await user.click(screen.getByRole('button', { name: 'New person' }));
  const dialog = await screen.findByRole('dialog', { name: 'New person' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Create' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  const card = await screen.findByRole('region', { name: 'Person C' });
  expect(within(card).getByText('No samples yet')).toBeInTheDocument();
});

test('a new person is made from a photo after its face is shown', async () => {
  const api = await box();
  const enrolling = vi.spyOn(api, 'enrolFacePhoto');
  const making = vi.spyOn(api, 'createFaceIdentity');
  const user = renderFaces(api);
  await peopleList();

  await user.click(screen.getByRole('button', { name: 'New person' }));
  const dialog = await screen.findByRole('dialog', { name: 'New person' });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await pickPhoto(user, dialog);
  expect(
    await within(dialog).findByRole('img', { name: 'The face found in the photo' }),
  ).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Create' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(making).not.toHaveBeenCalled();
  expect(enrolling.mock.calls[0]?.[0]).toMatchObject({ name: 'Person C' });
  const card = await screen.findByRole('region', { name: 'Person C' });
  expect(within(card).getByText('1 sample')).toBeInTheDocument();
});

test("a photo shows the face found before it is saved to a person's samples", async () => {
  const api = await box();
  const checking = vi.spyOn(api, 'checkFacePhoto');
  const enrolling = vi.spyOn(api, 'enrolFacePhoto');
  const user = renderFaces(api);
  const card = await open(user, 'Person B');

  await user.click(within(card).getByRole('button', { name: 'Upload photo' }));
  const dialog = await screen.findByRole('dialog', { name: 'Upload a photo of Person B' });
  expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();
  await pickPhoto(user, dialog);

  expect(
    await within(dialog).findByRole('img', { name: 'The face found in the photo' }),
  ).toBeInTheDocument();
  expect(checking.mock.calls[0]?.[0]).toMatchObject({ width: 4, height: 4 });
  expect(enrolling).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(enrolling.mock.calls[0]?.[0]).toMatchObject({ identityId: 'person-b' });
  await waitFor(async () => {
    expect((await api.getFaceIdentity('person-b')).samples).toHaveLength(2);
  });
});

test('a photo Bullseye refuses says why on the button that chose it, and nothing is saved', async () => {
  const api = await box();
  const enrolling = vi.spyOn(api, 'enrolFacePhoto');
  const refusing: ApiClient = {
    ...api,
    checkFacePhoto: () =>
      Promise.reject(
        new ApiError({
          type: PROBLEM_VALIDATION,
          title: 'The request is not valid',
          status: 422,
          errors: [
            {
              path: 'photo',
              message: 'This photo holds 2 faces. Give a photo of one person alone.',
            },
          ],
        }),
      ),
  };
  const user = renderFaces(refusing);
  const card = await open(user, 'Person B');

  await user.click(within(card).getByRole('button', { name: 'Upload photo' }));
  const dialog = await screen.findByRole('dialog', { name: 'Upload a photo of Person B' });
  await pickPhoto(user, dialog);

  expect(await within(dialog).findByText(/This photo holds 2 faces/)).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(enrolling).not.toHaveBeenCalled();
});

test('a sample is removed from the card, and on touch a select mode removes several', async () => {
  const api = await box();
  await api.addFaceSample('person-a', { sightingId: 'face-3' });
  const removing = vi.spyOn(api, 'removeFaceSample');
  const user = renderFaces(api);
  const card = await open(user, 'Person A');
  const samples = await within(card).findByRole('list', { name: 'Samples of Person A' });
  expect(within(samples).getAllByRole('listitem')).toHaveLength(2);

  await user.click(within(card).getByRole('button', { name: 'Select' }));
  for (const box of within(samples).getAllByRole('checkbox')) await user.click(box);
  await user.click(within(card).getByRole('button', { name: 'Remove 2' }));
  // Several go only once confirmed (PR 546 review).
  const dialog = await screen.findByRole('dialog', { name: 'Remove 2 samples of Person A' });
  expect(removing).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Remove' }));

  await waitFor(() => {
    expect(removing).toHaveBeenCalledTimes(2);
  });
  await waitFor(async () => {
    expect((await api.getFaceIdentity('person-a')).samples).toHaveLength(0);
  });
});

test('removing several that fails partway says how many were not removed, and keeps them picked', async () => {
  const api = await box();
  await api.addFaceSample('person-a', { sightingId: 'face-3' });
  const first = (await api.getFaceIdentity('person-a')).samples[0]?.id;
  const refusing: ApiClient = {
    ...api,
    removeFaceSample: (identityId, sampleId) =>
      sampleId === first
        ? api.removeFaceSample(identityId, sampleId)
        : Promise.reject(
            new ApiError({
              type: 'urn:bullseye:problem:forbidden',
              title: 'You may not remove it',
              status: 403,
            }),
          ),
  };
  const user = renderFaces(refusing);
  const card = await open(user, 'Person A');
  const samples = await within(card).findByRole('list', { name: 'Samples of Person A' });
  await user.click(within(card).getByRole('button', { name: 'Select' }));
  for (const box of within(samples).getAllByRole('checkbox')) await user.click(box);
  await user.click(within(card).getByRole('button', { name: 'Remove 2' }));
  const dialog = await screen.findByRole('dialog', { name: 'Remove 2 samples of Person A' });
  await user.click(within(dialog).getByRole('button', { name: 'Remove' }));

  // The one that went is gone; the one refused stays picked, and the button says so.
  const left = await within(card).findByRole('button', { name: 'Remove 1' });
  await waitFor(() => {
    expect(left).toHaveAccessibleDescription(/1 sample was not removed: You may not remove it/);
  });
  expect((await api.getFaceIdentity('person-a')).samples).toHaveLength(1);
  expect(within(card).getAllByRole('checkbox', { checked: true })).toHaveLength(1);
});

test('a sample from a sighting opens Identify for another person', async () => {
  const api = await box();
  await api.addFaceSample('person-a', { sightingId: 'face-3' });
  const user = renderFaces(api);
  const card = await open(user, 'Person A');
  const samples = await within(card).findByRole('list', { name: 'Samples of Person A' });
  await user.click(within(card).getByRole('button', { name: 'Select' }));
  const boxes = within(samples).getAllByRole('checkbox');
  await user.click(boxes[1] as HTMLElement);

  await user.click(within(card).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  // The person it is a sample of is not offered, and no new person is made from it here.
  expect(within(dialog).queryByRole('option', { name: 'Person A' })).toBeNull();
  expect(await within(dialog).findByRole('option', { name: 'Person B' })).toBeInTheDocument();
});

/** The tiles of "Seen N times": the person's sightings, newest first. */
async function seenTiles(name: string) {
  const seen = await screen.findByRole('region', { name: `Sightings of ${name}` });
  // Can be a sample first, then Too small or unclear.
  await waitFor(() => {
    expect(within(seen).getAllByRole('listitem').length).toBeGreaterThan(1);
  });
  return within(seen).getAllByRole('listitem');
}

test('a sighting Bullseye may keep is added as a sample from Seen N times, busy on its button', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api);
  const card = await open(user, 'Person A');
  expect(await within(card).findByText('1 sample')).toBeInTheDocument();
  // Person A's newest sighting (face-1, 120 px) may be a sample.
  const [newest] = await seenTiles('Person A');
  if (!newest) throw new Error('no sighting');
  const add = within(newest).getByRole('button', { name: 'Add as sample' });
  expect(add).toBeEnabled();

  await user.click(add);

  // Nothing to confirm: it is the same person. The samples grid shows it once Bullseye answers.
  expect(adding).toHaveBeenCalledWith('person-a', { sightingId: 'face-1' });
  expect(await within(card).findByText('2 samples')).toBeInTheDocument();
  const samples = await within(card).findByRole('list', { name: 'Samples of Person A' });
  await waitFor(() => {
    expect(within(samples).getAllByRole('listitem')).toHaveLength(2);
  });
  // Now a sample, the sighting offers no add again.
  const [again] = await seenTiles('Person A');
  expect(
    within(again as HTMLElement).getByRole('button', { name: 'Add as sample' }),
  ).toBeDisabled();
  expect(within(again as HTMLElement).getByText('Already a sample')).toBeInTheDocument();
});

test('a face under the 80 px sample floor says why, and its Add as sample is disabled', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api);
  await open(user, 'Person A');
  // face-4: 70 px, recognised on a camera lowered to 64 px, but under the sample floor.
  const tiles = await seenTiles('Person A');
  const small = tiles[1] as HTMLElement;

  // It is under Too small or unclear: no Add, and its (i) says why.
  expect(within(small).queryByRole('button', { name: 'Add as sample' })).toBeNull();
  await user.click(within(small).getByRole('button', { name: 'Why not a sample' }));
  expect(await screen.findByText('Too small: 70 px, needs 80')).toBeInTheDocument();
  expect(adding).not.toHaveBeenCalled();
});

test('a sample whose sighting Bullseye would no longer take is not moved: its adds are disabled with the reason', async () => {
  const api = await box();
  await api.addFaceSample('person-a', { sightingId: 'face-3' });
  // Since added, its face is no longer fit to be a sample (a camera's faces.min_size raised, say).
  const later: ApiClient = {
    ...api,
    listFaceSightings: async (query) => {
      // On Bullseye a sighting's id is its track's; the mock names them apart, so the face is
      // asked by its sighting id here and answered as Bullseye would.
      if (query?.objects?.includes('face-3')) {
        const all = await api.listFaceSightings();
        const face = all.items.find((one) => one.id === 'face-3');
        if (!face) throw new Error('no face-3');
        const sample = {
          eligible: false,
          reason: 'low_quality',
          sizePx: 110,
          neededPx: 80,
        } as const;
        return { items: [{ ...face, objectId: 'face-3', sample }], next: null };
      }
      return api.listFaceSightings(query);
    },
  };
  const adding = vi.spyOn(later, 'addFaceSample');
  const user = renderFaces(later);
  const card = await open(user, 'Person A');
  const samples = await within(card).findByRole('list', { name: 'Samples of Person A' });
  await user.click(within(card).getByRole('button', { name: 'Select' }));
  await user.click(within(samples).getAllByRole('checkbox')[1] as HTMLElement);
  await user.click(within(card).getByRole('button', { name: /who is this|identify/i }));
  const dialog = await screen.findByRole('dialog');
  await user.click(await within(dialog).findByRole('option', { name: 'Person B' }));

  await waitFor(() => {
    expect(within(dialog).getByRole('button', { name: 'Add' })).toBeDisabled();
  });
  expect(within(dialog).getByText('Not sharp or frontal')).toBeInTheDocument();
  expect(adding).not.toHaveBeenCalled();
});

test('faces at view shows the people without a change', async () => {
  // The faces feature at view reads; manage changes. Bullseye refuses the rest.
  const api = await box();
  const user = renderFaces(api, VIEWER);
  const card = await open(user, 'Person A');
  expect(within(card).queryByRole('textbox', { name: 'Name' })).toBeNull();
  expect(within(card).queryByRole('button', { name: 'Delete' })).toBeNull();
  expect(within(card).queryByRole('button', { name: 'Save' })).toBeNull();
  expect(within(card).queryByRole('button', { name: 'Upload photo' })).toBeNull();
  expect(within(card).queryByRole('button', { name: 'Change' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'People' }));
  expect(screen.queryByRole('button', { name: /New person/ })).toBeNull();
});

test('on a wide screen the first person is open, and the card closes once Save succeeds', async () => {
  stubViewportWidth(1440);
  const api = await box();
  const user = renderFaces(api);
  // Wider than a phone the list and the first person's card stand side by side.
  const card = await screen.findByRole('region', { name: 'Person A' });
  expect(screen.getByRole('list', { name: 'People' })).toBeInTheDocument();

  await user.type(within(card).getByRole('textbox', { name: 'Name' }), ' 2');
  await user.click(within(card).getByRole('button', { name: 'Save' }));

  // Closed on success (owner's rule): no card, the list with the new name.
  await waitFor(() => {
    expect(screen.queryByRole('region', { name: /^Person A/ })).toBeNull();
  });
  const list = screen.getByRole('list', { name: 'People' });
  expect(await within(list).findByRole('button', { name: /^Person A 2/ })).toBeInTheDocument();
});

test("a person's page offers New filter to one who only views faces, and Open filter once one tells them", async () => {
  const api = await box();
  const user = renderFaces(api, { ...VIEWER });
  const page = await open(user, 'Person A');
  await user.click(await within(page).findByRole('button', { name: 'New filter for Person A' }));
  expect(window.location.hash).toBe('#/events?newFilterFor=person-a&newFilterName=Person+A');
  cleanup();

  const made = await api.createFilter({
    name: 'Person A',
    visibility: 'private',
    conditions: { version: 1, all: [{ kind: 'identity_match', identities: ['person-a'] }] },
  });
  forgetFilters(api);
  // One that does not notify me is no reason to hide the way to one that does.
  const untold = await open(renderFaces(api), 'Person A');
  expect(
    await within(untold).findByRole('button', { name: 'New filter for Person A' }),
  ).toBeInTheDocument();
  cleanup();

  await api.putMyFilterSubscription(made.id, { channels: null, nudge: 0 });
  const again = await open(renderFaces(api), 'Person A');
  await user.click(await within(again).findByRole('button', { name: 'Open filter for Person A' }));
  expect(window.location.hash).toBe(`#/events?filter=${made.id}&edit=1`);
});

test('the dialog of a new person takes nothing while it saves, so nothing goes with it', async () => {
  const api = await box();
  const user = renderFaces({ ...api, createFaceIdentity: () => new Promise(() => undefined) });
  await peopleList();
  await user.click(screen.getByRole('button', { name: 'New person' }));
  const dialog = await screen.findByRole('dialog', { name: 'New person' });
  const name = within(dialog).getByRole('textbox', { name: 'Name' });
  await user.type(name, 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Create' }));
  await user.type(name, ' 2');
  expect(name).toHaveValue('Person C');
});
