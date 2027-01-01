import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterCondition, Me, ModuleInfo, SavedFilter } from '../api/types';
import { FilterEditor, newFilterDraft } from '../filters/FilterEditor';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { chooseOption } from '../test/chooseOption';
import faces from './faces/manifest.json';
import plates from './plates/manifest.json';
import { MODULES_CHANGED } from './useModules';

/*
 * "On a list" and "By name" in the filter editor: the lists of every module that has them, and whom
 * and what every module knows by name, each under its own module's words, with nothing in the core
 * that names a module. The mock has a face list "Staff" and a plate list "Staff", "Person A" and
 * "Person B", and the vehicle "Grey van".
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
  answers?: Record<string, () => Response | Promise<Response>>;
  /** Runs once the box is set up, before the editor is drawn. */
  before?: () => void;
  /** Only plates are on. */
  platesOnly?: boolean;
  /** A module this app has no folder for, on. */
  foreign?: boolean;
}

/** The modules as the box of the last editor drawn has them. */
let MODULES_ON: ModuleInfo[] = [];

const json = (body: unknown, status = 200) => Response.json(body, { status });

async function renderEditor({
  me = ADMIN_ME,
  held,
  ofModule,
  answers = {},
  before,
  platesOnly = false,
  foreign = false,
}: Setup = {}) {
  const box = createMockControlPlane(Date.now(), {
    catalogued: [...faces.models, ...plates.models],
  });
  // A device of mine is set up: what the sentence says without one is filters/noDevice.test.tsx's.
  await createApiClient({ fetch: box.fetch }).addPushDevice({
    endpoint: 'https://push.example/one',
    keys: { p256dh: 'a', auth: 'b' },
    label: 'Chrome on Android',
  });
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'analysis.plates': true, 'analysis.face_recognition': !platesOnly },
  });
  MODULES_ON = await createApiClient({ fetch: box.fetch }).listModules();
  before?.();
  const written: FilterCondition[][] = [];
  const fetch: Fetch = async (input, init) => {
    const route = `${init?.method ?? 'GET'} ${input.replace(/^.*api\/v1\//, '').replace(/\?.*$/, '')}`;
    const answer = answers[route];
    if (answer !== undefined) return answer();
    if (route === 'GET filters/held') return json(filter);
    if (/^(POST filters|PUT filters\/[^/]+)$/.test(route) && typeof init?.body === 'string') {
      const { conditions } = JSON.parse(init.body) as { conditions?: { all: FilterCondition[] } };
      if (conditions !== undefined) written.push(conditions.all);
    }
    if (foreign && route === 'GET badges/lists')
      return json({ items: [{ id: 'badge-night', name: 'Night shift', anything: 1 }] });
    if (foreign && route === 'GET badges/holders')
      return json({ items: [{ id: 'badge-7', name: 'Holder 7', anything: 1 }] });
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
          contributes: {
            settings: [],
            filterConditions: ['list_match', 'identity_match'],
            byName: { label: 'Badge holders', read: 'holders', route: '/badges' },
          },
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

test('a module this app does not know brings its lists and names by its manifest alone', async () => {
  const { user } = await renderEditor({ foreign: true });
  const card = await add(user, 'On a list');
  expect(await listBox(card, 'Badge lists', 'Night shift')).toBeInTheDocument();
  const names = await add(user, 'By name');
  expect(await listBox(names, 'Badge holders', 'Holder 7')).toBeInTheDocument();
});

test('a list hidden from me or deleted is counted, said and kept by a change', async () => {
  const { user, written } = await renderEditor({
    me: NO_FACES,
    held: [{ kind: 'list_match', lists: ['face-list-staff', 'list-staff', 'l-gone'] }],
  });
  const card = await screen.findByRole('region', { name: 'On a list' });
  expect(await within(card).findByText(/^2 lists you are not shown/)).toHaveTextContent(
    /A deleted list matches nothing new\.$/,
  );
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

test('one filter takes a person and a vehicle by name', async () => {
  const { user, written, onSavedAs } = await renderEditor();
  const card = await add(user, 'By name');
  await user.click(await listBox(card, 'People', 'Person A'));
  await user.click(await listBox(card, 'Vehicles', 'Grey van'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(written.at(-1)).toContainEqual({
    kind: 'identity_match',
    identities: ['person-a', 'vehicle-van'],
  });
  // One card takes them all, so a second is not offered.
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  expect(await screen.findByRole('menuitem', { name: 'On a list' })).toBeInTheDocument();
  expect(screen.queryByRole('menuitem', { name: 'By name' })).toBeNull();
});

/** The one sentence under the filter's name. */
const sentence = () => screen.getByTestId('filter-sentence');
/** The filter these tests hold does not notify me yet. */
const NOT_FOLLOWED = {
  'GET filters/held/subscription': () => json({ subscription: null, urgency: 'normal' }),
};

test('the sentence under the name follows each change, and says whether the filter notifies me', async () => {
  const { user } = await renderEditor({
    held: [{ kind: 'identity_match', identities: ['vehicle-van'] }],
    answers: NOT_FOLLOWED,
  });
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('Grey van, on any camera. Does not notify me.');
  });
  const card = screen.getByRole('region', { name: 'By name' });
  await user.click(await listBox(card, 'People', 'Person A'));
  await user.click(await screen.findByRole('switch', { name: 'Notify me' }));
  expect(sentence()).toHaveTextContent('Grey van or Person A, on any camera. Notifies me.');
  await user.click(screen.getByRole('checkbox', { name: 'Gate' }));
  expect(sentence()).toHaveTextContent(/^Camera Gate, Grey van or Person A\. Notifies me\.$/);
});

test("a filter's lists are said by name too, and a new filter says that it is every event", async () => {
  await renderEditor({
    held: [{ kind: 'list_match', lists: ['face-list-staff'] }],
    answers: NOT_FOLLOWED,
  });
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('On Staff, on any camera. Does not notify me.');
  });
  cleanup();
  await renderEditor();
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('Every event, on any camera. Does not notify me.');
  });
});

test('someone who is shown no names is not told that none were added', async () => {
  const { user } = await renderEditor({
    me: NO_FACES,
    answers: { 'GET plates/vehicles': () => json({ items: [] }) },
  });
  const card = await add(user, 'By name');
  expect(await within(card).findByRole('status')).toHaveTextContent(
    /^None you are shown\s*An administrator can add one\.$/,
  );
});

test('a filter of a person saved before vehicles had names opens as it was', async () => {
  const { user, written } = await renderEditor({
    held: [{ kind: 'identity_match', identities: ['person-b'] }],
  });
  const card = await screen.findByRole('region', { name: 'By name' });
  expect(await listBox(card, 'People', 'Person B')).toBeChecked();
  expect(within(card).queryByText(/you are not shown/)).toBeNull();
  await user.click(await listBox(card, 'Vehicles', 'Grey van'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(written).toEqual([
      [{ kind: 'identity_match', identities: ['person-b', 'vehicle-van'] }],
    ]);
  });
});

test('names hidden from me or deleted are counted and kept by a change, never shown by id', async () => {
  const { user, written } = await renderEditor({
    me: NO_FACES,
    held: [{ kind: 'identity_match', identities: ['person-a', 'vehicle-van', 'gone'] }],
  });
  const card = await screen.findByRole('region', { name: 'By name' });
  expect(await within(card).findByText(/^2 names you are not shown are kept/)).toHaveTextContent(
    /matches nothing new\.$/,
  );
  expect(within(card).queryByRole('group', { name: 'People' })).toBeNull();
  expect(card).not.toHaveTextContent('person-a');
  await user.click(await listBox(card, 'Vehicles', 'Grey van'));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(written).toEqual([[{ kind: 'identity_match', identities: ['person-a', 'gone'] }]]);
  });
});

test('names that could not be read are never called deleted, and are read again when asked', async () => {
  let broken = true;
  const { user } = await renderEditor({
    held: [{ kind: 'identity_match', identities: ['person-a'] }],
    answers: {
      'GET faces/identities': () =>
        broken
          ? json({ type: 'about:blank', title: 'Broken', status: 500 }, 500)
          : json({ items: [{ id: 'person-a', name: 'Person A' }] }),
    },
  });
  const card = await screen.findByRole('region', { name: 'By name' });
  expect(await within(card).findByText('The names could not be read.')).toBeInTheDocument();
  expect(within(card).queryByText(/you are not shown/)).toBeNull();
  broken = false;
  await user.click(within(card).getByRole('button', { name: 'Try again' }));
  expect(await listBox(card, 'People', 'Person A')).toBeChecked();
});

test('a copy leaves out the people and vehicles I am not shown, and says so before it is saved', async () => {
  const { user, written, onSavedAs } = await renderEditor({
    me: NO_FACES,
    held: [
      { kind: 'list_match', lists: ['face-list-staff', 'list-staff'] },
      { kind: 'identity_match', identities: ['person-a', 'vehicle-van'] },
    ],
  });
  await listBox(await screen.findByRole('region', { name: 'By name' }), 'Vehicles', 'Grey van');
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Save as copy' })).toBeEnabled();
  });
  await user.click(screen.getByRole('button', { name: 'Save as copy' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
  expect(within(dialog).getByText(/^1 name you are not shown is left out/)).toBeInTheDocument();
  expect(within(dialog).getByText(/^1 list you are not shown is left out/)).toBeInTheDocument();
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'My copy');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(written).toEqual([
    [
      { kind: 'list_match', lists: ['list-staff'] },
      { kind: 'identity_match', identities: ['vehicle-van'] },
    ],
  ]);
});

test('a copy that would name no one I am shown is not offered, and the editor says why', async () => {
  await renderEditor({
    me: NO_FACES,
    held: [{ kind: 'identity_match', identities: ['person-a'] }],
  });
  expect(
    await screen.findByText(
      "This filter can't be copied: one of its conditions asks only for lists or names you are not shown.",
    ),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeDisabled();
});

test("a second list in a list's own filter can be taken off, its own can not", async () => {
  const { user, written } = await renderEditor({
    held: [{ kind: 'list_match', lists: ['list-staff', 'face-list-staff'] }],
    ofModule: 'plates',
    answers: {
      'GET plates/lists': () =>
        json({ items: [{ id: 'list-staff', name: 'Staff', ruleId: 'held' }] }),
    },
  });
  const card = await screen.findByRole('region', { name: 'On a list' });
  expect(await listBox(card, 'Plate lists', 'Staff')).toBeDisabled();
  expect(within(card).queryByRole('button', { name: 'Remove On a list' })).toBeNull();
  const second = await listBox(card, 'Face lists', 'Staff');
  await waitFor(() => {
    expect(second).toBeEnabled();
  });
  await user.click(second);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(written).toEqual([[{ kind: 'list_match', lists: ['list-staff'] }]]);
  });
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

test('a filter takes one On a list, as a second would have to match too; the card takes them all', async () => {
  const { user } = await renderEditor();
  await add(user, 'On a list');
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  expect(await screen.findByRole('menuitem', { name: 'By name' })).toBeInTheDocument();
  expect(screen.queryByRole('menuitem', { name: 'On a list' })).toBeNull();
});

test("a list's own filter offers no second list", async () => {
  const { user } = await renderEditor({
    held: [{ kind: 'list_match', lists: ['list-staff'] }],
    ofModule: 'plates',
  });
  await listBox(await screen.findByRole('region', { name: 'On a list' }), 'Plate lists', 'Staff');
  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  expect(await screen.findByRole('menuitem', { name: 'By name' })).toBeInTheDocument();
  expect(screen.queryByRole('menuitem', { name: 'On a list' })).toBeNull();
});

test('a copy leaves out the lists I am not shown, and says so before it is saved', async () => {
  const { user, written, onSavedAs } = await renderEditor({
    me: NO_FACES,
    held: [{ kind: 'list_match', lists: ['face-list-staff', 'list-staff'] }],
  });
  const card = await screen.findByRole('region', { name: 'On a list' });
  await listBox(card, 'Plate lists', 'Staff');
  await user.click(await screen.findByRole('button', { name: 'Save as copy' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
  expect(within(dialog).getByText(/^1 list you are not shown is left out/)).toBeInTheDocument();
  await user.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'My copy');
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(written).toEqual([[{ kind: 'list_match', lists: ['list-staff'] }]]);
});

test('a copy that would have none of its lists left is not offered, and the editor says why', async () => {
  await renderEditor({
    me: NO_FACES,
    held: [
      { kind: 'camera', include: ['gate'], leaveOut: [] },
      { kind: 'list_match', lists: ['face-list-staff'] },
    ],
  });
  expect(
    await screen.findByText(
      "This filter can't be copied: one of its conditions asks only for lists or names you are not shown.",
    ),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Save as copy' })).toBeDisabled();
});

test.each([
  ['the lists', 'GET plates/lists'],
  ['the modules', 'GET modules'],
])(
  'a copy is off while %s cannot be read, says so at its button, and comes back',
  async (_, route) => {
    let broken = true;
    const answers: Setup['answers'] = {};
    const { user } = await renderEditor({
      held: [{ kind: 'list_match', lists: ['list-staff'] }],
      answers,
      before: () => {
        answers[route] = () => {
          if (broken) return json({ type: 'about:blank', title: 'Broken', status: 500 }, 500);
          return json(
            route === 'GET modules' ? MODULES_ON : { items: [{ id: 'list-staff', name: 'Staff' }] },
          );
        };
      },
    });
    const foot = (await screen.findByText(/^This filter can't be copied yet/)).closest('p');
    expect(foot).toHaveTextContent('its lists could not be read');
    expect(screen.getByRole('button', { name: 'Save as copy' })).toBeDisabled();

    broken = false;
    await user.click(within(foot as HTMLElement).getByRole('button', { name: 'Try again' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Save as copy' })).toBeEnabled();
    });
    expect(screen.queryByText(/^This filter can't be copied/)).toBeNull();
  },
);

test("of two lists in a list's own filter its own is locked, wherever it stands, and the other goes", async () => {
  const { user } = await renderEditor({
    held: [
      { kind: 'list_match', lists: ['face-list-staff'] },
      { kind: 'list_match', lists: ['list-staff'] },
    ],
    ofModule: 'plates',
    answers: {
      'GET plates/lists': () =>
        json({ items: [{ id: 'list-staff', name: 'Staff', ruleId: 'held' }] }),
    },
  });
  await waitFor(() => {
    expect(screen.getAllByRole('button', { name: 'Remove On a list' })).toHaveLength(1);
  });
  await user.click(screen.getByRole('button', { name: 'Remove On a list' }));
  const card = screen.getByRole('region', { name: 'On a list' });
  expect(await listBox(card, 'Plate lists', 'Staff')).toBeDisabled();
  expect(within(card).queryByRole('group', { name: 'Face lists' })).toBeNull();
});

test('At most once every says that a list keeps to its own break, only on a filter with a list', async () => {
  const words = "Matches of a list follow that list's break, not this one.";
  const { user } = await renderEditor();
  await user.click(await screen.findByRole('switch', { name: 'Notify me' }));
  expect((await screen.findAllByText('At most once every')).length).toBeGreaterThan(0);
  expect(screen.queryByText(words)).toBeNull();
  await add(user, 'On a list');
  expect(await screen.findByText(words)).toBeInTheDocument();
});

test('someone who may not make a list is told who may, and is not sent to a page that refuses them', async () => {
  const { user } = await renderEditor({
    me: NO_FACES,
    answers: { 'GET plates/lists': () => json({ items: [] }) },
  });
  const card = await add(user, 'On a list');
  expect(await within(card).findByRole('status')).toHaveTextContent(
    /^No lists yet\s*An administrator can make one\.$/,
  );
  expect(within(card).queryByRole('button', { name: /^Open/ })).toBeNull();
});

test('an older read that lands late never takes the place of a newer one', async () => {
  const late: ((answer: Response) => void)[] = [];
  let asked = 0;
  const { user } = await renderEditor({
    answers: {
      'GET faces/lists': () => {
        asked += 1;
        // The first fails; the second is slow; the third answers at once.
        if (asked === 1) return json({ type: 'about:blank', title: 'Broken', status: 500 }, 500);
        return new Promise<Response>((resolve) => {
          late.push(resolve);
        });
      },
    },
  });
  const card = await add(user, 'On a list');
  await user.click(await within(card).findByRole('button', { name: 'Try again' }));
  // The modules are read again (a switch was saved elsewhere), so the lists are too.
  window.dispatchEvent(new Event(MODULES_CHANGED));
  await waitFor(() => {
    expect(late).toHaveLength(2);
  });
  late[1]?.(json({ items: [{ id: 'new', name: 'Newer' }] }));
  expect(await listBox(card, 'Face lists', 'Newer')).toBeInTheDocument();
  late[0]?.(json({ items: [{ id: 'old', name: 'Older' }] }));
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(within(card).queryByRole('checkbox', { name: 'Older' })).toBeNull();
  expect(within(card).getByRole('checkbox', { name: 'Newer' })).toBeInTheDocument();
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

/** My subscription to the filter, and my channels in Settings, as the server answers them. */
const FOLLOWED = {
  id: 'sub-held',
  userId: ADMIN_ME.id,
  filterId: 'held',
  channels: ['push'],
  level: 'normal',
  breakSeconds: null as number | null,
  quietHours: null,
  setBy: 'self',
  setByUserId: null,
  policy: 'may_leave',
  pausedUntil: null as string | null,
  mayLeave: true,
  followsLevel: true,
  nudge: 0,
  urgency: 'normal' as string,
};
const DELIVERY = {
  channels: { normal: ['push'], important: ['push'], critical: ['push'] } as Record<
    string,
    string[]
  >,
  quietHours: null,
  timeZone: null,
  boxTimeZone: 'UTC',
  pausedUntil: null as string | null,
  available: ['push', 'email'],
  unreachable: [],
};
const followedBy = (
  subscription: Partial<typeof FOLLOWED>,
  delivery: Partial<typeof DELIVERY> | 'broken' = {},
) => ({
  'GET filters/held/subscription': () =>
    json({
      subscription: { ...FOLLOWED, ...subscription },
      urgency: subscription.urgency ?? 'normal',
    }),
  'GET notifications/delivery': () =>
    delivery === 'broken'
      ? json({ type: 'about:blank', title: 'Broken', status: 500 }, 500)
      : json({ ...DELIVERY, ...delivery }),
});
const LATER = new Date(2099, 10, 7, 18, 0).toISOString();

test.each([
  ['my channels', followedBy({}), 'Notifies me.'],
  ['a pause of its own', followedBy({ pausedUntil: LATER }), 'Paused until 7 Nov 2099, 18:00.'],
  ['a pause of all', followedBy({}, { pausedUntil: LATER }), 'Paused until 7 Nov 2099, 18:00.'],
  // A critical notice goes through a pause of all, never through the filter's own.
  [
    'critical in a pause of all',
    followedBy({ urgency: 'critical' }, { pausedUntil: LATER }),
    'Notifies me.',
  ],
  [
    'critical in its own pause',
    followedBy({ urgency: 'critical', pausedUntil: LATER }),
    'Paused until 7 Nov 2099, 18:00.',
  ],
  ['a pause that is over', followedBy({ pausedUntil: '2020-01-02T03:04:05Z' }), 'Notifies me.'],
  [
    'no channel at its level',
    followedBy({}, { channels: { normal: [], important: ['push'], critical: ['push'] } }),
    'Does not notify me: no channel is on.',
  ],
  [
    'a channel of its own that the server cannot send by',
    followedBy({ followsLevel: false, channels: ['email'] }, { available: ['push'] }),
    'Does not notify me: no channel is on.',
  ],
  // Critical is a promise about the hour, not about a channel: with none on, nothing is sent.
  [
    'critical with no channel',
    followedBy(
      { urgency: 'critical' },
      { channels: { normal: ['push'], important: ['push'], critical: [] } },
    ),
    'Does not notify me: no channel is on.',
  ],
  [
    'critical made quieter, to a level with no channel',
    followedBy(
      { urgency: 'critical', nudge: -1 },
      { channels: { normal: ['push'], important: [], critical: ['push'] } },
    ),
    'Does not notify me: no channel is on.',
  ],
  [
    'critical by a channel of its own that the server cannot send by',
    followedBy(
      { urgency: 'critical', followsLevel: false, channels: ['email'] },
      { available: ['push'] },
    ),
    'Does not notify me: no channel is on.',
  ],
  // Not known is not said.
  ['channels that could not be read', followedBy({}, 'broken'), ''],
])('the sentence says what would come of it: %s', async (_, answers, tells) => {
  await renderEditor({
    held: [{ kind: 'identity_match', identities: ['vehicle-van'] }],
    answers,
  });
  await waitFor(() => {
    expect(sentence().textContent).toBe(`Grey van, on any camera. ${tells}`.trim());
  });
});

test('the line under For me says no channel too, where a critical filter was made quieter', async () => {
  const { user } = await renderEditor({
    held: [{ kind: 'identity_match', identities: ['vehicle-van'] }],
    answers: followedBy(
      { urgency: 'critical', nudge: -1 },
      { channels: { normal: ['push'], important: [], critical: ['push'] } },
    ),
  });
  const notify = await screen.findByRole('region', { name: 'Notify me' });
  await user.click(await within(notify).findByRole('button', { name: 'More' }));
  expect(
    await within(notify).findByText('Important: no channel in your Settings, not sent'),
  ).toBeInTheDocument();
});

test('a pause chosen in the editor is in the sentence before Save', async () => {
  const { user } = await renderEditor({
    held: [{ kind: 'identity_match', identities: ['vehicle-van'] }],
    answers: followedBy({}),
  });
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('Notifies me.');
  });
  await chooseOption('Pause', 'For 8 hours', user);
  expect(sentence()).toHaveTextContent(/on any camera\. Paused until \d+ \w+ \d{4}, \d\d:\d\d\.$/);
});

test('a shorter time under At most once every says that each name keeps its 5 minutes', async () => {
  const words = 'Each name tells you at most once every 5 minutes, also with a shorter time here.';
  const { user } = await renderEditor({
    held: [{ kind: 'identity_match', identities: ['vehicle-van'] }],
    answers: followedBy({ breakSeconds: 300 }),
  });
  const notify = await screen.findByRole('region', { name: 'Notify me' });
  expect(
    await within(notify).findByRole('combobox', { name: 'At most once every' }),
  ).toHaveTextContent('5 min');
  expect(within(notify).queryByText(words)).toBeNull();
  await chooseOption('At most once every', '1 min', user);
  expect(within(notify).getByText(words)).toBeInTheDocument();
  cleanup();

  // A filter with no name in it keeps to the time chosen.
  await renderEditor({
    held: [{ kind: 'label', include: ['vehicle'], leaveOut: [] }],
    answers: followedBy({ breakSeconds: 60 }),
  });
  const plain = await screen.findByRole('region', { name: 'Notify me' });
  expect(
    await within(plain).findByRole('combobox', { name: 'At most once every' }),
  ).toHaveTextContent('1 min');
  expect(within(plain).queryByText(words)).toBeNull();
});
