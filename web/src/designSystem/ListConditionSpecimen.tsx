import { useState } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterCondition } from '../api/types';
import { Button } from '../components/Button';
import { SettingGroup, SettingNote } from '../components/SettingRow';
import { LIST_CONDITION, ModuleListsProvider } from '../modules/listCondition';
import { DoDont } from './DoDont';

/*
 * "On a list" in the filter editor, on the design-system page: the card draws the lists of every
 * module of the made-up box that has them, found by its manifest and switched on.
 */

const WITH_LISTS = Object.values(
  import.meta.glob<{
    models: string[];
    switch: { setting: string };
    contributes?: { filterConditions?: string[] };
  }>('../modules/*/manifest.json', { eager: true, import: 'default' }),
).filter((manifest) => manifest.contributes?.filterConditions?.includes('list_match'));

const box = createMockControlPlane(undefined, {
  catalogued: WITH_LISTS.flatMap((manifest) => manifest.models),
});
const ready = createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
  values: Object.fromEntries(WITH_LISTS.map((manifest) => [manifest.switch.setting, true])),
});
const DS_LISTS_API = createApiClient({
  fetch: async (input, init) => {
    await ready;
    return box.fetch(input, init);
  },
});

/** The card as the editor gives it: a filter of a plate list, and of one list that was deleted. */
function Picked() {
  const { Card } = LIST_CONDITION;
  const [condition, setCondition] = useState<FilterCondition>({
    kind: 'list_match',
    lists: ['list-staff', 'ds-gone'],
  });
  return (
    <Card
      condition={condition}
      onChange={setCondition}
      onLeave={() => undefined}
      writable
      action={<Button variant="link">Remove</Button>}
    />
  );
}

export function ListConditionSpecimen() {
  return (
    <ApiContext value={DS_LISTS_API}>
      <DoDont
        good={{
          example: (
            <ModuleListsProvider>
              <Picked />
            </ModuleListsProvider>
          ),
          why: 'Every module’s lists in one card, each under its own name; a deleted one counted and kept.',
        }}
        bad={{
          example: (
            <SettingGroup title="What">
              <SettingNote>Kept as it is, saved unchanged: On a list</SettingNote>
            </SettingGroup>
          ),
          why: 'A condition its module offers that nobody can see into, change or add.',
        }}
      />
    </ApiContext>
  );
}
