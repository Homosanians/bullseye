import { render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { EventExplain, FilterCondition, Me, SavedFilter } from '../../api/types';
import { conditionWords, filterSummary } from '../../filters/conditionWords';
import { explainPanel } from '../../filters/explainWords';
import { FilterEditor, newFilterDraft } from '../../filters/FilterEditor';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { useModuleConditionWords } from '../conditions';

/*
 * Smart search's two filter conditions in the filter editor (1g Task 14, D14): Appearance (an
 * attribute and its values as chips, how sure in words) and Described as (a sentence and how sure
 * in words). Contributed by the module: offered only while it is on.
 */

vi.setConfig({ testTimeout: 20_000 });

interface Write {
  method: string;
  path: string;
  body: unknown;
}

/** The editor on the demo box; Smart search on everywhere unless `on` is false. */
async function renderEditor({
  on = true,
  workerAway = false,
  modelMissing = false,
  filter = newFilterDraft(ADMIN_ME),
  saved,
  me = ADMIN_ME,
}: {
  on?: boolean;
  workerAway?: boolean;
  modelMissing?: boolean;
  filter?: SavedFilter;
  /** A filter made on the box first, through the API, and opened. */
  saved?: Parameters<ApiClient['createFilter']>[0];
  me?: Me;
} = {}) {
  const box = createMockControlPlane(Date.now(), {
    modelsFor: ['smart_search'],
    smartSearchWorkerAway: workerAway,
    smartSearchModelMissing: modelMissing,
  });
  if (on) {
    await createApiClient({ fetch: box.fetch }).updateSettings({
      values: { 'analysis.smart_search': true },
    });
  }
  if (saved) filter = await createApiClient({ fetch: box.fetch }).createFilter(saved);
  const writes: Write[] = [];
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    if (method !== 'GET' && !input.includes('preview')) {
      writes.push({
        method,
        path: input.replace(/^api\/v1\//, ''),
        body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
      });
    }
    return box.fetch(input, init);
  };
  const onSavedAs = vi.fn();
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin me={me}>
        <FilterEditor
          filter={filter}
          cameras={[
            { id: 'gate', name: 'Gate' },
            { id: 'yard', name: 'Yard' },
          ]}
          search={{ cameras: [], sources: [], types: [] }}
          onSavedAs={onSavedAs}
          onChanged={vi.fn()}
          onDeleted={vi.fn()}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { user: userEvent.setup(), writes, onSavedAs };
}

const savedConditions = (writes: readonly Write[]): FilterCondition[] =>
  writes
    .filter((write) => write.method === 'POST' && write.path === 'filters')
    .flatMap((write) => (write.body as { conditions: { all: FilterCondition[] } }).conditions.all);

async function addCondition(user: ReturnType<typeof userEvent.setup>, name: string) {
  await user.click(await screen.findByRole('button', { name: 'Add condition' }));
  await user.click(await screen.findByRole('menuitem', { name }));
  return screen.findByRole('region', { name });
}

test('appearance values are toggle chips and save on the button', async () => {
  const { user, writes, onSavedAs } = await renderEditor();
  const card = await addCondition(user, 'Appearance');
  // The attribute in words, never its code.
  await chooseOption('What', 'Top colour', user);
  const values = within(card).getByRole('group', { name: 'Values' });
  const red = await within(values).findByRole('button', { name: 'Red' });
  expect(red).toHaveAttribute('aria-pressed', 'false');
  await user.click(red);
  await user.click(within(values).getByRole('button', { name: 'Blue' }));
  expect(red).toHaveAttribute('aria-pressed', 'true');
  expect(card.textContent).not.toMatch(/upper_color|_/);
  // How sure is a word: the default is Good.
  expect(within(card).getByRole('radio', { name: 'Good' })).toBeChecked();

  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toBeEnabled();
  await user.click(save);
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(savedConditions(writes)).toContainEqual({
    kind: 'attribute',
    attribute: 'upper_color',
    values: ['red', 'blue'],
  });
  // The save's state is the button's: no status line.
  expect(screen.queryByText(/^Saved/)).toBeNull();
});

test('strong only raises the least confidence; good leaves the module minimum', async () => {
  const { user, writes, onSavedAs } = await renderEditor();
  const card = await addCondition(user, 'Appearance');
  await user.click(await within(card).findByRole('button', { name: 'Black' }));
  await user.click(within(card).getByRole('radio', { name: 'Strong' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(savedConditions(writes)).toContainEqual({
    kind: 'attribute',
    attribute: 'upper_color',
    values: ['black'],
    minConfidence: 0.8,
  });
});

test('describes shows the strength words, not numbers', async () => {
  const { user, writes, onSavedAs } = await renderEditor();
  const card = await addCondition(user, 'Described as');
  const strength = within(card).getByRole('radiogroup', { name: 'At least' });
  expect(
    within(strength)
      .getAllByRole('radio')
      .map((radio) => radio.closest('label')?.textContent),
  ).toEqual(['Good', 'Strong']);
  expect(card.textContent).not.toMatch(/\d/);
  await user.type(within(card).getByRole('textbox', { name: 'Words' }), 'a person in a red jacket');
  await user.click(within(card).getByRole('radio', { name: 'Strong' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(onSavedAs).toHaveBeenCalled();
  });
  expect(savedConditions(writes)).toContainEqual({
    kind: 'describes',
    text: 'a person in a red jacket',
    strength: 'strong',
  });
});

test('a sentence the box could not read is said at its field, and Save carries the mark', async () => {
  const { user, onSavedAs } = await renderEditor({ workerAway: true });
  const card = await addCondition(user, 'Described as');
  const words = within(card).getByRole('textbox', { name: 'Words' });
  await user.type(words, 'a white van');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(words).toHaveAttribute('aria-invalid', 'true');
  });
  expect(within(card).getByText(/This sentence has not been read/)).toBeInTheDocument();
  expect(onSavedAs).not.toHaveBeenCalled();
});

test('a sentence saved without a text model installed names the model, never the worker', async () => {
  const { user, onSavedAs } = await renderEditor({ modelMissing: true });
  const card = await addCondition(user, 'Described as');
  const words = within(card).getByRole('textbox', { name: 'Words' });
  await user.type(words, 'a white van');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(words).toHaveAttribute('aria-invalid', 'true');
  });
  expect(within(card).getByText(/its text model is not installed/)).toBeInTheDocument();
  expect(within(card).queryByText(/worker is away/)).toBeNull();
  expect(onSavedAs).not.toHaveBeenCalled();
});

test('the conditions are not offered while the module is off', async () => {
  const kept: SavedFilter = {
    ...newFilterDraft(ADMIN_ME),
    id: 'red-tops',
    name: 'Red tops',
    revision: 1,
    conditions: {
      version: 1,
      all: [{ kind: 'attribute', attribute: 'upper_color', values: ['red'] }],
    },
  };
  const { user } = await renderEditor({ on: false, filter: kept });
  await user.click(await screen.findByRole('button', { name: 'Add condition' }));
  const menu = screen.getByRole('menu', { name: 'Conditions to add' });
  expect(within(menu).queryByRole('menuitem', { name: 'Appearance' })).toBeNull();
  expect(within(menu).queryByRole('menuitem', { name: 'Described as' })).toBeNull();
  // A filter that holds one keeps it, said by its kind's name, never its code.
  expect(screen.queryByRole('region', { name: 'Appearance' })).toBeNull();
  expect(screen.getByText(/^Kept as it is, saved unchanged: Appearance/)).toBeInTheDocument();
});

test('why is this here names the attribute and its score', () => {
  const { result } = renderHook(() => useModuleConditionWords());
  const explain: EventExplain = {
    eventId: 'e1',
    filter: {
      ...newFilterDraft(ADMIN_ME),
      id: 'red-tops',
      name: 'Red tops',
      conditions: {
        version: 1,
        all: [
          { kind: 'attribute', attribute: 'upper_color', values: ['red', 'blue'] },
          { kind: 'describes', text: 'a red jacket', strength: 'good' },
        ],
      },
    },
    revision: 1,
    asItIsNow: false,
    conditions: [
      { index: 0, kind: 'attribute', state: 'matched', value: 'red', score: 0.91, word: 'strong' },
      { index: 1, kind: 'describes', state: 'matched', score: 0.141, word: 'good' },
    ],
    notices: [],
    urgency: 'normal',
    keepsFootage: false,
  };
  const panel = explainPanel(explain, {
    camera: (id) => id,
    zone: () => 'a zone',
    conditions: result.current,
  });
  expect(panel.conditions.map((row) => [row.label, row.value])).toEqual([
    ['Top colour: red or blue', 'red, strong 0.91'],
    ['Described as “a red jacket”', 'good 0.14'],
  ]);
  for (const row of panel.conditions) expect(`${row.label} ${row.value}`).not.toMatch(/%|·|_/);
});

test("a filter's line and sentence name the attribute and its values in words", () => {
  const { result } = renderHook(() => useModuleConditionWords());
  const words = result.current;
  const lower: FilterCondition = {
    kind: 'attribute',
    attribute: 'lower_color',
    values: ['blue', 'grey'],
    minConfidence: 0.8,
  };
  expect(conditionWords(lower, undefined, undefined, words)).toBe(
    'Bottom colour: blue or grey, strong only',
  );
  expect(
    filterSummary([lower, { kind: 'describes', text: 'a white van', strength: 'good' }], {
      camera: (id) => id,
      zone: () => 'a zone',
      conditions: words,
    }),
  ).toBe('bottom colour blue or grey, looks like “a white van”');
});

test('a least confidence saved as another number is kept, said as it is, until Good or Strong is picked', async () => {
  const { user, writes } = await renderEditor({
    saved: {
      name: 'Red tops, 0.6',
      visibility: 'private',
      conditions: {
        version: 1,
        all: [{ kind: 'attribute', attribute: 'upper_color', values: ['red'], minConfidence: 0.6 }],
      },
    },
  });
  const card = await screen.findByRole('region', { name: 'Appearance' });
  const kept = await within(card).findByRole('radio', { name: 'At least 0.6' });
  expect(kept).toBeChecked();
  expect(kept).toBeDisabled();
  // Another edit keeps it as it was saved.
  await user.click(await within(card).findByRole('button', { name: 'Blue' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(writes.some((write) => write.method === 'PUT')).toBe(true);
  });
  const put = writes.find((write) => write.method === 'PUT')?.body as {
    conditions: { all: FilterCondition[] };
  };
  expect(put.conditions.all).toContainEqual({
    kind: 'attribute',
    attribute: 'upper_color',
    values: ['red', 'blue'],
    minConfidence: 0.6,
  });
  // Good puts it back to the module's own minimum: the number goes, and so does its state.
  await user.click(within(card).getByRole('radio', { name: 'Good' }));
  expect(within(card).queryByRole('radio', { name: 'At least 0.6' })).toBeNull();
});

test('on a filter I may not change, the value chips are disabled like the rest of the card', async () => {
  const shared: SavedFilter = {
    ...newFilterDraft(ADMIN_ME),
    id: 'shared-red',
    name: 'Red tops',
    visibility: 'public',
    ownerUserId: null,
    revision: 1,
    conditions: {
      version: 1,
      all: [{ kind: 'attribute', attribute: 'upper_color', values: ['red'] }],
    },
  };
  await renderEditor({
    filter: shared,
    me: { ...ADMIN_ME, id: 'vic', name: 'Vic', isAdmin: false, level: 'viewOnly' },
  });
  const card = await screen.findByRole('region', { name: 'Appearance' });
  const red = await within(card).findByRole('button', { name: 'Red' });
  expect(red).toBeDisabled();
  expect(red).toHaveAttribute('aria-pressed', 'true');
  expect(within(card).getByRole('combobox', { name: 'What' })).toBeDisabled();
  expect(within(card).getByRole('radio', { name: 'Strong' })).toBeDisabled();
});

test('an attribute the box does not ship is refused on the What row, named in words', async () => {
  const draft: SavedFilter = {
    ...newFilterDraft(ADMIN_ME),
    conditions: { version: 1, all: [{ kind: 'attribute', attribute: 'hat', values: ['yes'] }] },
  };
  const { user } = await renderEditor({ filter: draft });
  const card = await screen.findByRole('region', { name: 'Appearance' });
  // While the box is read: skeletons, no words and never a code.
  expect(within(card).queryByRole('combobox', { name: 'What' })).toBeNull();
  expect(within(card).getAllByTestId('skeleton-bone').length).toBeGreaterThan(0);
  expect(card.textContent).not.toMatch(/\bhat\b|_/);
  // Then its reserved words.
  const what = await within(card).findByRole('combobox', { name: 'What' });
  expect(what).toHaveTextContent('Hat');
  expect(card.textContent).not.toMatch(/\bhat\b|_/);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(what).toHaveAttribute('aria-invalid', 'true');
  });
  expect(within(card).getByText('Give an attribute Bullseye can tell apart.')).toBeInTheDocument();
});
