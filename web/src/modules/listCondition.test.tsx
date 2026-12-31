import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterCondition, Me, ModuleInfo, SavedFilter } from '../api/types';
import { FilterEditor, newFilterDraft } from '../filters/FilterEditor';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import faces from './faces/manifest.json';
import plates from './plates/manifest.json';

/*
 * "On a list" in the filter editor: the lists of every module that has them, each under its own
 * module's words, with nothing in the core that names a module. The mock has a face list "Staff"
 * and a plate list "Staff".
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

const NO_FACES: Me = {
  ...ADMIN_ME,
  id: 'viewer',
  name: 'Viewer',
  isAdmin: false,
  level: 'viewOnly',
  features: { faces: 'none', plates: 'view' },
};

interface Setup {
  me?: Me;
  /** The conditions the filter holds; none for a new filter. */
  held?: FilterCondition[];
  /** The filter is the own one of a list of this module. */
  ofModule?: string;
  /** Answers instead of the box, by method and path. */
  answers?: Record<string, () => Response>;
  /** Only plates are on. */
  platesOnly?: boolean;
  /** A module this app has no folder for, on. */
  foreign?: boolean;
}

const json = (body: unknown, status = 200) => Response.json(body, { status });

async function renderEditor({
  me = ADMIN_ME,
  held,
  ofModule,
  answers = {},
  platesOnly = false,
  foreign = false,
}: Setup = {}) {
  const box = createMockControlPlane(Date.now(), {
    catalogued: [...faces.models, ...plates.models],
  });
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'analysis.plates': true, 'analysis.face_recognition': !platesOnly },
  });
  const written: FilterCondition[][] = [];
  const fetch: Fetch = async (input, init) => {
    const route = `${init?.method ?? 'GET'} ${input.replace(/^.*api\/v1\//, '').replace(/\?.*$/, '')}`;
    const answer = answers[route];
    if (answer !== undefined) return answer();
    if (/^(POST filters|PUT filters\/[^/]+)$/.test(route) && typeof init?.body === 'string') {
      const { conditions } = JSON.parse(init.body) as { conditions?: { all: FilterCondition[] } };
      if (conditions !== undefined) written.push(conditions.all);
    }
    if (foreign && route === 'GET badges/lists')
      return json({ items: [{ id: 'badge-night', name: 'Night shift', anything: 1 }] });
    const response = await box.fetch(input, init);
    if (!foreign) return response;
    if (route === 'GET modules') {
      const modules = (await response.json()) as ModuleInfo[];
      const like = modules.find((one) => one.id === 'plates') as ModuleInfo;
      return json([
        ...modules,
        {
          ...like,
          id: 'badges',
          name: 'Badges',
          apiPrefix: '/api/v1/badges',
          contributes: { settings: [], filterConditions: ['list_match'] },
        },
      ]);
    }
    if (route === 'GET filters') {
      const list = (await response.json()) as { groups: object[] };
      const group = { id: 'badges', label: 'Badge lists', order: 230, route: '/badges/lists' };
      return json({ ...list, groups: [...list.groups, group] });
    }
    return response;
  };
  const filter: SavedFilter =
    held === undefined
      ? newFilterDraft(me)
      : {
          ...newFilterDraft(me),
          id: 'held',
          name: 'Held',
          conditions: { version: 1, all: held },
          ...(ofModule === undefined
            ? {}
            : { visibility: 'public' as const, ownerUserId: null, module: ofModule }),
        };
  const onSavedAs = vi.fn();
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={me}>
        <FilterEditor
          filter={filter}
          cameras={[{ id: 'gate', name: 'Gate' }]}
          search={{ cameras: [], sources: [], types: [] }}
          onSavedAs={onSavedAs}
          onChanged={vi.fn()}
          onDeleted={vi.fn()}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { user: userEvent.setup(), written, onSavedAs };
}

async function add(user: ReturnType<typeof userEvent.setup>, name: string) {
  await user.click(await screen.findByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name }));
  return screen.findByRole('region', { name });
}

/** A list's box in its module's group, once the lists are read (their skeleton is a group too). */
const listBox = (card: HTMLElement, group: string, name: string) =>
  waitFor(() =>
    within(within(card).getByRole('group', { name: group })).getByRole('checkbox', { name }),
  );

test('the lists of every module are offered under its own words, and one filter takes both', async () => {
  const { user, written, onSavedAs } = await renderEditor();
  const card = await add(user, 'On a list');
  await user.click(await listBox(card, 'Face lists', 'Staff'));
  await user.click(await listBox(card, 'Plate lists', 'Staff'));

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(written.at(-1)).toContainEqual({
    kind: 'list_match',
    lists: ['face-list-staff', 'list-staff'],
  });
});

test('a module this app does not know brings its lists by its manifest alone', async () => {
  const { user } = await renderEditor({ foreign: true });
  const card = await add(user, 'On a list');
  expect(await listBox(card, 'Badge lists', 'Night shift')).toBeInTheDocument();
});

test('a list hidden from me or deleted is counted, said and kept by a change', async () => {
  const { user, written } = await renderEditor({
    me: NO_FACES,
    held: [{ kind: 'list_match', lists: ['face-list-staff', 'list-staff', 'l-gone'] }],
  });
  const card = await screen.findByRole('region', { name: 'On a list' });
  expect(await within(card).findByText(/^2 lists you are not shown/)).toBeInTheDocument();
  expect(within(card).queryByRole('group', { name: 'Face lists' })).toBeNull();
  expect(card).not.toHaveTextContent('face-list-staff');

  await user.click(within(card).getByRole('checkbox', { name: 'Staff' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(written).toEqual([[{ kind: 'list_match', lists: ['face-list-staff', 'l-gone'] }]]);
  });
});

test('lists that could not be read are never called deleted, and are read again when asked', async () => {
  let broken = true;
  const { user } = await renderEditor({
    held: [{ kind: 'list_match', lists: ['face-list-staff', 'list-staff'] }],
    answers: {
      'GET faces/lists': () =>
        broken
          ? json({ type: 'about:blank', title: 'Broken', status: 500 }, 500)
          : json({ items: [{ id: 'face-list-staff', name: 'Staff' }] }),
    },
  });
  const card = await screen.findByRole('region', { name: 'On a list' });
  expect(await within(card).findByText('The lists could not be read.')).toBeInTheDocument();
  expect(within(card).queryByText(/you are not shown/)).toBeNull();

  broken = false;
  await user.click(within(card).getByRole('button', { name: 'Try again' }));
  expect(await listBox(card, 'Face lists', 'Staff')).toBeChecked();
});

test('with no list yet the card leads to where they are made, and asks before a draft is lost', async () => {
  const { user } = await renderEditor({
    platesOnly: true,
    answers: { 'GET plates/lists': () => json({ items: [] }) },
  });
  const card = await add(user, 'On a list');
  expect(await within(card).findByRole('status')).toHaveTextContent(/^No lists yet/);
  await user.click(within(card).getByRole('button', { name: 'Open Plate lists' }));
  expect(window.location.hash).toBe('');

  const question = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  await user.click(within(question).getByRole('button', { name: 'Discard changes' }));
  expect(window.location.hash).toBe('#/plates/lists');
});

test("a list's own filter shows its list and lets no one untick or remove it", async () => {
  await renderEditor({ held: [{ kind: 'list_match', lists: ['list-staff'] }], ofModule: 'plates' });
  const card = await screen.findByRole('region', { name: 'On a list' });
  const list = await listBox(card, 'Plate lists', 'Staff');
  expect(list).toBeChecked();
  expect(list).toBeDisabled();
  expect(within(card).queryByRole('button', { name: 'Remove On a list' })).toBeNull();
  // Nothing to pick, so another module's lists are not drawn.
  expect(within(card).queryByRole('group', { name: 'Face lists' })).toBeNull();
});

test('what the server refuses about the lists is said on the card', async () => {
  const { user } = await renderEditor({
    answers: {
      'POST filters': () =>
        json(
          {
            type: 'urn:bullseye:problem:validation',
            title: 'Invalid',
            status: 422,
            errors: [{ path: 'conditions.all[0].lists', message: 'Give 1 to 100 lists.' }],
          },
          422,
        ),
    },
  });
  const card = await add(user, 'On a list');
  await listBox(card, 'Face lists', 'Staff');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await within(card).findByText('Give 1 to 100 lists.')).toBeInTheDocument();
});
