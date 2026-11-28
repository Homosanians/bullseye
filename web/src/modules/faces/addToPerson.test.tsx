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
 * The faces docs' two gaps, at 375 px against the mock (made-up people "Person A" and "Person B"):
 * Add to person on any face or group of unknown faces, which adds it to a person the manager picks
 * and asks first when the face names someone else; and Upload a photo, which shows the face Bullseye
 * found before anything is saved, on a person's card and in New person.
 */

vi.mock('./photoPixels', () => ({
  photoPixels: () => Promise.resolve({ width: 4, height: 4, bgr: new Uint8Array(48) }),
}));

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

const cardOf = async (name: string) =>
  (await screen.findByRole('heading', { name })).closest(
    'section, article, div[class]',
  ) as HTMLElement;

async function pickPhoto(user: ReturnType<typeof userEvent.setup>, within_: HTMLElement) {
  const input = within_.querySelector('input[type="file"]');
  if (!(input instanceof HTMLInputElement)) throw new Error('no file input');
  await user.upload(input, new File([new Uint8Array(10)], 'photo.jpg', { type: 'image/jpeg' }));
}

async function pick(user: ReturnType<typeof userEvent.setup>, dialog: HTMLElement, name: string) {
  await user.click(await within(dialog).findByRole('combobox', { name: 'Person' }));
  await user.click(within(dialog).getByRole('option', { name }));
}

test('a sighting is added to the person picked and the dialog closes on success', async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = renderFaces(api, 'sightings');
  const row = await screen.findByTestId('sighting-face-3');

  await user.click(within(row).getByRole('button', { name: 'Add to person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to person' });
  await pick(user, dialog, 'Person B');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).toHaveBeenCalledTimes(1);
  expect(adding).toHaveBeenCalledWith('person-b', { sightingId: 'face-3' });
  expect((await api.getFaceIdentity('person-b')).samples).toHaveLength(2);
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
  const row = await screen.findByTestId('sighting-face-1');

  await user.click(within(row).getByRole('button', { name: 'Add to person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to person' });
  await pick(user, dialog, 'Person B');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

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
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });

  await user.click(within(groups).getByRole('button', { name: 'Add to person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to person' });
  await pick(user, dialog, 'Person B');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).toHaveBeenCalledWith('group-1', { identityId: 'person-b' });
  expect(await screen.findByText('No unknown faces')).toBeInTheDocument();
});

test("a photo shows the face found before it is saved to a person's samples", async () => {
  const api = await box();
  const checking = vi.spyOn(api, 'checkFacePhoto');
  const enrolling = vi.spyOn(api, 'enrolFacePhoto');
  const user = renderFaces(api);
  const card = await cardOf('Person B');

  await user.click(within(card).getByRole('button', { name: 'Upload a photo' }));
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
  expect(enrolling.mock.calls[0]?.[0].token).toMatch(/^photo-/);
  expect(within(await cardOf('Person B')).getByText('2 samples')).toBeInTheDocument();
});

test('a new person is made from a photo after its face is shown', async () => {
  const api = await box();
  const enrolling = vi.spyOn(api, 'enrolFacePhoto');
  const making = vi.spyOn(api, 'createFaceIdentity');
  const user = renderFaces(api);
  await screen.findByRole('heading', { name: 'Person A' });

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
  expect(enrolling.mock.calls[0]?.[0].token).toMatch(/^photo-/);
  expect(within(await cardOf('Person C')).getByText('1 sample')).toBeInTheDocument();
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
  const card = await cardOf('Person B');

  await user.click(within(card).getByRole('button', { name: 'Upload a photo' }));
  const dialog = await screen.findByRole('dialog', { name: 'Upload a photo of Person B' });
  await pickPhoto(user, dialog);

  expect(await within(dialog).findByText(/This photo holds 2 faces/)).toBeInTheDocument();
  expect(within(dialog).queryByRole('img', { name: 'The face found in the photo' })).toBeNull();
  expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(enrolling).not.toHaveBeenCalled();
});

test("a group with no face fit to enrol says so on the button, in Bullseye's words", async () => {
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
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });
  await user.click(within(groups).getByRole('button', { name: 'Add to person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to person' });
  await pick(user, dialog, 'Person B');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  expect(
    await within(dialog).findByText(/No face of this group is at least 80 pixels/),
  ).toBeInTheDocument();
});

test('a group of unknown faces is made a new person from Add to person', async () => {
  // Add to person could only pick someone enrolled. New person asks a name and
  // names the group through the naming endpoint, as a new person even when it looks like someone.
  const api = await box();
  const naming = vi.spyOn(api, 'nameFaceGroup');
  const adding = vi.spyOn(api, 'addFaceGroupToPerson');
  const user = renderFaces(api, 'unknown');
  const groups = await screen.findByRole('list', { name: 'Unknown faces' });

  await user.click(within(groups).getByRole('button', { name: 'Add to person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to person' });
  expect(within(dialog).queryByRole('textbox', { name: 'Name' })).toBeNull();
  await pick(user, dialog, 'New person');
  // The name is asked next: the focus moves to it.
  await waitFor(() => {
    expect(within(dialog).getByRole('textbox', { name: 'Name' })).toHaveFocus();
  });
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(adding).not.toHaveBeenCalled();
  expect(naming).toHaveBeenCalledWith('group-1', {
    name: 'Person C',
    listIds: [],
    resolve: 'newPerson',
  });
  expect((await api.listFaceIdentities()).map((one) => one.name)).toContain('Person C');
});

test('a sighting is made a new person from Add to person, and a name is asked first', async () => {
  const api = await box();
  const naming = vi.spyOn(api, 'addFaceToList');
  const user = renderFaces(api, 'sightings');
  const row = await screen.findByTestId('sighting-face-3');

  await user.click(within(row).getByRole('button', { name: 'Add to person' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to person' });
  await pick(user, dialog, 'New person');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  expect(within(dialog).getByText('Give it a name.')).toBeInTheDocument();
  expect(naming).not.toHaveBeenCalled();

  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Person C');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(naming).toHaveBeenCalledWith('face-3', {
    name: 'Person C',
    listIds: [],
    resolve: 'newPerson',
  });
});
