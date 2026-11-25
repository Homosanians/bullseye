import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ScanFace } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { AREAS, type Area } from '../../screens/areas';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { COMING_LATER } from '../comingLater';
import { Faces } from './Faces';
import manifest from './manifest.json';
import { SCREENS } from './screens';

/*
 * 1h Task 7: the Faces screen's People and Lists tabs, at 375 px (a phone), against the mock,
 * whose people are made up ("Person A" on "Staff", "Person B"). The screen is built but, while the
 * manifest marks faces "Coming later", it is no area at all.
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

test('the faces screen is no area while face recognition is coming later', () => {
  expect(COMING_LATER.has('faces')).toBe(true);
  expect(SCREENS).toEqual({});
  expect(AREAS.some((area) => area.id === 'faces')).toBe(false);
});

test('deleting a person asks for confirmation and names what goes', async () => {
  const api = await box();
  const user = renderFaces(api);
  const card = await cardOf('Person A');

  await user.click(within(card).getByRole('button', { name: 'Delete' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete Person A' });

  // It names the samples, the lists and the sightings' faces that go, and that the events stay.
  expect(dialog).toHaveTextContent(/their 1 sample/);
  expect(dialog).toHaveTextContent(/every list/);
  expect(dialog).toHaveTextContent(/every sighting that named them/);
  expect(dialog).toHaveTextContent(/The events stay/);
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
});
