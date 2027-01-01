import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { FilterCondition, Me } from '../../api/types';
import { FilterEditor, newFilterDraft } from '../../filters/FilterEditor';
import { FilterRules } from '../../filters/FilterRules';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import manifest from './manifest.json';

/*
 * A person by name and Unknown face are conditions of a saved filter, drawn in the filter editor
 * only while faces are on and the user views them. The mock's people are made up ("Person A",
 * "Person B").
 */

afterEach(() => {
  cleanup();
});

const NO_FACES: Me = {
  ...ADMIN_ME,
  id: 'viewer',
  name: 'Viewer',
  isAdmin: false,
  level: 'viewOnly',
  features: { faces: 'none' },
};

async function renderEditor({
  on = true,
  me = ADMIN_ME,
  saved,
  noPeople = false,
}: {
  on?: boolean;
  me?: Me;
  /** Bullseye shows the user no people at all. */
  noPeople?: boolean;
  saved?: Parameters<ReturnType<typeof createApiClient>['createFilter']>[0];
} = {}) {
  const box = createMockControlPlane(Date.now(), { catalogued: manifest.models });
  if (on) {
    await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
      values: { 'analysis.face_recognition': true },
    });
  }
  const filter = saved
    ? await createApiClient({ fetch: box.fetch }).createFilter(saved)
    : newFilterDraft(me);
  const posted: FilterCondition[][] = [];
  const fetch: Fetch = (input, init) => {
    if (noPeople && (init?.method ?? 'GET') === 'GET' && /faces\/identities$/.test(input))
      return Promise.resolve(Response.json({ items: [] }));
    if (
      (init?.method ?? 'GET') === 'POST' &&
      /filters$/.test(input) &&
      typeof init?.body === 'string'
    )
      posted.push(
        (JSON.parse(init.body) as { conditions: { all: FilterCondition[] } }).conditions.all,
      );
    return box.fetch(input, init);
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
  return { user: userEvent.setup(), posted, onSavedAs };
}

test('a person and an unknown face are added in the editor and saved by id', async () => {
  const { user, posted, onSavedAs } = await renderEditor();
  await user.click(await screen.findByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name: 'By name' }));
  const card = await screen.findByRole('region', { name: 'By name' });
  await user.click(await within(card).findByRole('checkbox', { name: 'Person A' }));

  await user.click(screen.getByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Unknown face' }));
  expect(await screen.findByRole('region', { name: 'Unknown face' })).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  const all = posted.at(-1) ?? [];
  expect(all).toContainEqual({ kind: 'identity_match', identities: ['person-a'] });
  expect(all).toContainEqual({ kind: 'unknown_face' });
  // A name is never written into the filter: renaming the person keeps it.
  expect(JSON.stringify(all)).not.toContain('Person A');
});

test('with no people to show, their row is an empty state that leads to where they are added', async () => {
  const { user } = await renderEditor({ noPeople: true });
  await user.click(await screen.findByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name: 'By name' }));
  const card = await screen.findByRole('region', { name: 'By name' });
  // An empty list is an EmptyState: one line, no full stop (patterns/feedback.md, Empty).
  expect(await within(card).findByRole('status')).toHaveTextContent(/^None added yet/);
  expect(within(card).getByRole('button', { name: 'Open People' })).toBeInTheDocument();
  expect(within(card).queryByRole('checkbox')).toBeNull();
});

test('neither is offered while faces are off or to a user who does not view faces', async () => {
  for (const setup of [{ on: false }, { on: true, me: NO_FACES }]) {
    const { user } = await renderEditor(setup);
    await user.click(await screen.findByRole('button', { name: 'Add condition' }));
    expect(await screen.findAllByRole('menuitem')).not.toHaveLength(0);
    expect(screen.queryByRole('menuitem', { name: 'By name' })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'Unknown face' })).toBeNull();
    cleanup();
  }
});

test('a public filter holding a face condition takes no rule for everyone, and says why', async () => {
  await renderEditor({
    saved: {
      name: 'Faces',
      visibility: 'public',
      conditions: { version: 1, all: [{ kind: 'unknown_face' }] },
    },
  });
  const everyone = await screen.findByRole('region', { name: 'For everyone' });
  expect(within(everyone).getByText(/Everyone the filter tells is still told/)).toBeInTheDocument();
  expect(within(everyone).queryByRole('switch', { name: 'Keep footage' })).toBeNull();
});

test('a rule kept on a face filter may only be turned off or removed, and the card says why', async () => {
  const box = createMockControlPlane(Date.now(), { catalogued: manifest.models });
  const api = createApiClient({ fetch: box.fetch });
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } });
  const filter = await api.createFilter({
    name: 'Faces',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'unknown_face' }] },
  });
  await api.addFilterRule(filter.id, { kind: 'keep_footage' });
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <FilterRules filter={filter} />
      </AsAdmin>
    </ApiContext>,
  );
  const everyone = await screen.findByRole('region', { name: 'For everyone' });
  expect(within(everyone).getByText(/Everyone the filter tells is still told/)).toBeInTheDocument();
  expect(
    await within(everyone).findByRole('button', { name: 'Turn off Keep footage' }),
  ).toBeInTheDocument();
  expect(within(everyone).getByRole('button', { name: 'Remove Keep footage' })).toBeInTheDocument();
  expect(within(everyone).queryByRole('switch', { name: 'Keep footage' })).toBeNull();
  expect(within(everyone).queryByRole('radio', { name: 'Critical' })).toBeNull();
});
