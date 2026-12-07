import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Me, ModuleInfo } from '../../api/types';
import { withSearch } from '../../filters/filterDraft';
import { parseSearch, writeConditions } from '../../screens/search/searchAddress';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { searchFiltersOn, type ModuleSearch, type ReadPlace } from '../searchFilters';
import manifest from './manifest.json';
import { READ } from './reads';
import { SEARCH_FILTERS } from './searchFilters';

/*
 * Search's Person and Unknown faces (drawn by the faces module only while it is on),
 * a face's claim on a result, a feed row and the event's details, and a manager's Identify and
 * Right person / Wrong person there. The mock's people are made up ("Person A", "Person B").
 */

vi.setConfig({ testTimeout: 30_000 });

const NOW = Date.now();

const VIEWER: Me = {
  ...ADMIN_ME,
  id: 'viewer',
  name: 'Viewer',
  isAdmin: false,
  level: 'viewOnly',
  features: { faces: 'view' },
};

beforeEach(() => {
  stubViewportWidth(375);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

async function box(): Promise<ApiClient> {
  const mock = createMockControlPlane(NOW, { catalogued: manifest.models });
  const api = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } });
  return api;
}

async function facesModule(api: ApiClient, on: boolean): Promise<ModuleInfo> {
  const found = (await api.listModules()).find((module) => module.id === 'faces');
  if (found === undefined) throw new Error('The mock has no faces module');
  return { ...found, on, state: on ? 'on' : 'off' };
}

function renderRead(api: ApiClient, objectId: string, place: ReadPlace, me: Me = ADMIN_ME) {
  const { Read } = READ;
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <Read
          objectId={objectId}
          label="person"
          source="server_analytics"
          kind="face"
          cameraName="Gate"
          place={place}
        />
      </AsAdmin>
    </ApiContext>,
  );
}

test('the person filter is absent while faces are off', async () => {
  const api = await box();
  const off = await facesModule(api, false);
  const on = await facesModule(api, true);

  expect(searchFiltersOn([off]).map((filter) => filter.id)).toEqual([]);
  expect(searchFiltersOn([on]).map((filter) => filter.id)).toEqual(['person', 'unknown_faces']);
});

test('the person filter offers the people the user is shown and asks them by id', async () => {
  const api = await box();
  const user = userEvent.setup();
  const asked: ModuleSearch[] = [];
  const Person = SEARCH_FILTERS.person?.Filter;
  const Unknown = SEARCH_FILTERS.unknown_faces?.Filter;
  if (Person === undefined || Unknown === undefined) throw new Error('No faces search filters');
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <Person value={{}} onChange={(next) => asked.push(next)} />
        <Unknown value={{}} onChange={(next) => asked.push(next)} />
      </AsAdmin>
    </ApiContext>,
  );

  await user.click(await screen.findByRole('checkbox', { name: 'Person A' }));
  expect(asked.at(-1)).toEqual({ people: ['person-a'] });
  await user.click(screen.getByRole('switch', { name: 'Only unknown faces' }));
  expect(asked.at(-1)).toEqual({ unknownFaces: true });
});

test('a search keeps its people and unknown faces in the address', () => {
  const events = parseSearch('?person=person-a&person=person-b&unknownFaces=1').events;
  expect(events.people).toEqual(['person-a', 'person-b']);
  expect(events.unknownFaces).toBe(true);
  const written = new URLSearchParams();
  writeConditions(written, events);
  expect(written.getAll('person')).toEqual(['person-a', 'person-b']);
  expect(written.get('unknownFaces')).toBe('1');
});

test('a filter saved from a search keeps its people and unknown faces, both asked as either', () => {
  // Face conditions are a saved filter's too; each reader finds faces only on
  // cameras whose recordings they may watch.
  const both = withSearch(
    { version: 1, all: [] },
    { cameras: [], sources: [], types: [], people: ['person-a'], unknownFaces: true },
  );
  expect(both.all).toEqual([
    {
      kind: 'any_of',
      groups: [[{ kind: 'identity_match', identities: ['person-a'] }], [{ kind: 'unknown_face' }]],
    },
  ]);
  const person = withSearch(
    { version: 1, all: [] },
    { cameras: [], sources: [], types: [], people: ['person-a'] },
  );
  expect(person.all).toEqual([{ kind: 'identity_match', identities: ['person-a'] }]);
});

test('searching by person finds the faces that named them, never a suggestion', async () => {
  const api = await box();
  const named = await api.searchEvents({ people: ['person-a'] });
  expect(named.items.map((hit) => hit.details.objectId)).toEqual([
    'object-face-1',
    'object-face-4',
  ]);
  const unknown = await api.searchEvents({ unknownFaces: true });
  expect(unknown.items.map((hit) => hit.details.objectId)).toEqual([
    'object-face-2',
    'object-face-3',
  ]);
});

test('a search still asking a deleted person finds the others, as the box answers it', async () => {
  // The Events address keeps its people (a bookmark, Back): one deleted since finds nothing, never an error.
  const api = await box();
  await api.deleteFaceIdentity('person-b');
  const found = await api.searchEvents({ people: ['person-a', 'person-b'] });
  expect(found.items.map((hit) => hit.details.objectId)).toEqual([
    'object-face-1',
    'object-face-4',
  ]);
  expect((await api.searchEvents({ people: ['person-b'] })).items).toEqual([]);
});

test('an identity claim shows method and word', async () => {
  const api = await box();
  renderRead(api, 'object-face-1', 'card');
  const read = await screen.findByTestId('module-read');
  expect(within(read).getByText('Person A')).toBeInTheDocument();
  expect(within(read).getByText('face 82%, likely')).toBeInTheDocument();
  cleanup();

  // A suggestion is never a name: Unknown, and the suggestion on its own line.
  renderRead(api, 'object-face-2', 'feed');
  const suggested = await screen.findByTestId('module-read');
  expect(within(suggested).getByText('Unknown')).toBeInTheDocument();
  expect(
    within(suggested).getByText('Might be Person A, face crops + body 47%'),
  ).toBeInTheDocument();
  expect(within(suggested).queryByText('Person A')).toBeNull();
});

test('a viewer sees no Identify', async () => {
  const api = await box();
  renderRead(api, 'object-face-1', 'details', VIEWER);
  const read = await screen.findByTestId('module-read');
  expect(within(read).getByText('Person A')).toBeInTheDocument();
  expect(within(read).queryByRole('button', { name: 'Identify' })).toBeNull();
  expect(within(read).queryByRole('button', { name: 'Right person' })).toBeNull();
  expect(within(read).queryByRole('button', { name: 'Wrong person' })).toBeNull();
  cleanup();

  renderRead(api, 'object-face-1', 'details');
  const managed = await screen.findByTestId('module-read');
  // One Identify, never the two old dialogs' Add to list and Add to person.
  expect(within(managed).getByRole('button', { name: 'Identify' })).toBeInTheDocument();
  expect(within(managed).queryByRole('button', { name: 'Add to list' })).toBeNull();
  expect(within(managed).queryByRole('button', { name: 'Add to person' })).toBeNull();
  expect(within(managed).getByRole('button', { name: 'Right person' })).toBeInTheDocument();
  expect(within(managed).getByRole('button', { name: 'Wrong person' })).toBeInTheDocument();
});

test("the event's details say the face's quality, and why an unclear face is unclear", async () => {
  // The quality is shown in the details so the floor can be calibrated.
  const api = await box();
  renderRead(api, 'object-face-1', 'details');
  const clear = await screen.findByTestId('module-read');
  expect(within(clear).getByText('Face quality')).toBeInTheDocument();
  expect(within(clear).getByText(/^\d\.\d\d$/)).toBeInTheDocument();
  cleanup();

  const unclear: ApiClient = {
    ...api,
    listFaceSightings: async (query) => {
      const page = await api.listFaceSightings(query);
      return {
        ...page,
        items: page.items.map((one) => ({ ...one, quality: 0.06, unclear: 'turned' as const })),
      };
    },
  };
  renderRead(unclear, 'object-face-1', 'details');
  const read = await screen.findByTestId('module-read');
  expect(within(read).getByText('Face unclear')).toBeInTheDocument();
  expect(within(read).getByText('0.06, too unclear to recognise: turned away')).toBeInTheDocument();
  expect(within(read).queryByText('Person A')).toBeNull();
  expect(within(read).queryByRole('button')).toBeNull();
  cleanup();

  // A face no longer kept is not kept, never "low quality".
  const gone: ApiClient = {
    ...api,
    listFaceSightings: async (query) => {
      const page = await api.listFaceSightings(query);
      return {
        ...page,
        items: page.items.map((one) => ({ ...one, quality: null, unclear: 'gone' as const })),
      };
    },
  };
  renderRead(gone, 'object-face-1', 'details');
  const left = await screen.findByTestId('module-read');
  expect(within(left).getByText('Face not kept')).toBeInTheDocument();
  expect(within(left).getByText('Not kept')).toBeInTheDocument();
  expect(within(left).queryByText(/low quality|unclear/i)).toBeNull();
});

test('a verdict is saved on its own button', async () => {
  const api = await box();
  const user = userEvent.setup();
  const verdict = vi.spyOn(api, 'setFaceVerdict');
  renderRead(api, 'object-face-1', 'details');
  const read = await screen.findByTestId('module-read');
  await user.click(within(read).getByRole('button', { name: 'Right person' }));
  await waitFor(() => {
    expect(verdict).toHaveBeenCalledWith('face-1', 'right');
  });
  await waitFor(() => {
    expect(within(read).getByRole('button', { name: 'Right person' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
  });
});

test("Identify in the event's details offers the person the face names first", async () => {
  const api = await box();
  const adding = vi.spyOn(api, 'addFaceSample');
  const user = userEvent.setup();
  renderRead(api, 'object-face-1', 'details');
  const read = await screen.findByTestId('module-read');
  await user.click(within(read).getByRole('button', { name: 'Identify' }));
  const dialog = await screen.findByRole('dialog', { name: 'Identify' });
  const looks = await within(dialog).findByRole('group', { name: 'Looks like' });
  await user.click(within(looks).getByRole('option', { name: 'Person A' }));
  await user.click(await within(dialog).findByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Identify' })).toBeNull();
  });
  expect(adding).toHaveBeenCalledWith('person-a', { sightingId: 'face-1' });
});
