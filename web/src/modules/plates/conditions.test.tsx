import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { FilterCondition, SavedFilter } from '../../api/types';
import { FilterEditor, newFilterDraft } from '../../filters/FilterEditor';
import { withSearch } from '../../filters/filterDraft';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import manifest from './manifest.json';

/* A plate's text as a condition in the filter editor. Plates are made up. */

afterEach(cleanup);

async function renderEditor(filter: SavedFilter) {
  const box = createMockControlPlane(Date.now(), { catalogued: manifest.models });
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'analysis.plates': true },
  });
  const written: { conditions?: { all: FilterCondition[] } }[] = [];
  const fetch: Fetch = (input, init) => {
    if (/^(POST \S*filters|PUT \S*filters\/[^/]+)$/.test(`${init?.method ?? 'GET'} ${input}`))
      written.push(JSON.parse(init?.body as string) as (typeof written)[number]);
    // The server has the filter the editor is opened on.
    if (
      filter.id !== '' &&
      (init?.method ?? 'GET') === 'GET' &&
      input.endsWith(`/filters/${filter.id}`)
    )
      return Promise.resolve(Response.json(filter));
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={ADMIN_ME}>
        <FilterEditor
          filter={filter}
          cameras={[{ id: 'gate', name: 'Gate' }]}
          search={{ cameras: [], sources: [], types: [] }}
          onSavedAs={vi.fn()}
          onChanged={vi.fn()}
          onDeleted={vi.fn()}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { user: userEvent.setup(), written };
}

test('a plate is added in the editor and saved as typed', async () => {
  const { user, written } = await renderEditor(newFilterDraft(ADMIN_ME));
  await user.click(await screen.findByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Read text' }));
  const card = await screen.findByRole('region', { name: 'Read text' });
  const field = within(card).getByRole('textbox', { name: 'Plate' });
  expect(field).toHaveAttribute('maxlength', '32');
  await user.type(field, 'A12?BC45');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(written.at(-1)?.conditions?.all).toContainEqual({
      kind: 'text_match',
      text: 'A12?BC45',
    });
  });
});

test('a filter saved from Search opens with its plate and list, and goes back unchanged', async () => {
  const conditions = withSearch(
    { version: 1, all: [] },
    { cameras: [], sources: [], types: [], text: 'A12?BC45', lists: ['list-staff'] },
  );
  const saved: SavedFilter = {
    ...newFilterDraft(ADMIN_ME),
    id: 'searched',
    name: 'Searched',
    conditions,
  };
  const { user, written } = await renderEditor(saved);
  const card = await screen.findByRole('region', { name: 'Read text' });
  expect(within(card).getByRole('textbox', { name: 'Plate' })).toHaveValue('A12?BC45');
  const lists = await screen.findByRole('region', { name: 'On a list' });
  expect(await within(lists).findByRole('checkbox', { name: 'Staff' })).toBeChecked();
  expect(screen.queryByText(/Kept as it is/)).toBeNull();
  // Nothing touched: nothing to save, and a new name leaves the conditions out.
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  await user.type(screen.getByRole('textbox', { name: 'Name' }), ' 2');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(written).toHaveLength(1);
  });
  expect(written[0]?.conditions).toBeUndefined();
});
