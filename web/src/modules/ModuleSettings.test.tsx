import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { DETECTION_MODULE } from '../api/mockPhase1f';
import type { ModuleInfo, Settings, UpdateSettingsRequest } from '../api/types';
import { useSettingsScope } from '../screens/settings/useSettingsScope';
import type { FieldSpec } from './fieldSpecs';
import { ModuleSettings } from './ModuleSettings';

/*
 * The slot draws a module's row by its field spec, whatever the module: an ordered preference
 * (`ranked`) is the shared RankedList, first preferred, saved as the list in its order. Demo is a
 * module of this test only: its spec and its module entry stand in for a folder and `GET modules`.
 */

const DEMO_FIELDS: Readonly<Record<string, FieldSpec>> = {
  'demo.order': {
    control: 'ranked',
    label: 'Demo order',
    keywords: [],
    choices: () => [
      { value: 'aa-one', label: 'First kind' },
      { value: 'aa-two', label: 'Second kind' },
      { value: 'aa-three', label: 'Third kind' },
    ],
    empty: () => 'None: nothing is ordered',
  },
};

vi.mock('./fieldSpecs', async (importOriginal) => ({
  ...(await importOriginal<typeof import('./fieldSpecs')>()),
  fieldOf: (module: string, path: string) => (module === 'demo' ? DEMO_FIELDS[path] : undefined),
}));

// Demo takes a built-in module's shape (as contributions.test's demo does) and replaces what the slot reads.
const DEMO: ModuleInfo = {
  ...DETECTION_MODULE,
  id: 'demo',
  name: 'Demo',
  on: true,
  onCameras: [],
  state: 'on',
  switch: 'analysis.demo',
  settings: ['analysis.demo', 'demo.order'],
  screens: [],
  searchFilters: [],
  eventKinds: [],
  apiPrefix: '/api/v1/demo',
  contributes: {
    settings: [{ target: 'intelligence', title: 'Demo', order: 100, rows: ['demo.order'] }],
  },
  tables: [],
};

vi.mock('./useModules', async (importOriginal) => ({
  ...(await importOriginal<typeof import('./useModules')>()),
  useModules: () => [DEMO],
}));

const STORED: Settings = {
  values: [
    {
      path: 'demo.order',
      value: ['aa-one', 'aa-two'],
      source: 'global',
      unit: 'kinds',
      description: 'The kinds, first preferred.',
    },
  ],
  revision: 1,
};

function Demo({ onUpdate }: { onUpdate: (request: UpdateSettingsRequest) => void }) {
  const scope = useSettingsScope({
    layer: 'global',
    load: () => Promise.resolve(STORED),
    update: (request) => {
      onUpdate(request);
      return Promise.resolve(STORED);
    },
    ownPaths: ['demo.order'],
    inheritedValue: () => [],
  });
  return (
    <>
      <ModuleSettings target="intelligence" scope={scope} />
      <button
        type="button"
        onClick={() => {
          scope.save();
        }}
      >
        Save
      </button>
    </>
  );
}

test("a module's ranked spec is drawn as the shared ordered list, and a move is saved in its order", async () => {
  const user = userEvent.setup();
  const update = vi.fn();
  render(<Demo onUpdate={update} />);

  const card = await screen.findByRole('region', { name: 'Demo' });
  const list = within(card).getByRole('group', { name: 'Demo order' });
  expect(
    within(list)
      .getAllByRole('listitem')
      .map((item) => item.textContent),
  ).toEqual([expect.stringContaining('First kind'), expect.stringContaining('Second kind')]);
  expect(within(card).getByRole('combobox', { name: 'Add to Demo order' })).toBeInTheDocument();

  await user.click(within(card).getByRole('button', { name: 'Move Second kind up' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(update).toHaveBeenCalledWith(
    expect.objectContaining({ values: { 'demo.order': ['aa-two', 'aa-one'] } }),
  );
});
