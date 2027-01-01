import { useState } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterCondition } from '../api/types';
import { Button } from '../components/Button';
import { SettingGroup, SettingNote } from '../components/SettingRow';
import type { NamedKind } from '../filters/filterDraft';
import { ModuleThingsProvider, NAMED_CONDITIONS } from '../modules/namedConditions';
import { DoDont } from './DoDont';

/*
 * "On a list" and "By name" in the filter editor, on the design-system page: the cards draw the
 * lists, and the people and things, of every module of the made-up box that has them, found by its
 * manifest and switched on.
 */

const WITH_NAMES = Object.values(
  import.meta.glob<{
    models: string[];
    switch: { setting: string };
    contributes?: { filterConditions?: string[] };
  }>('../modules/*/manifest.json', { eager: true, import: 'default' }),
).filter((manifest) =>
  manifest.contributes?.filterConditions?.some((kind) => kind in NAMED_CONDITIONS),
);

const box = createMockControlPlane(undefined, {
  catalogued: WITH_NAMES.flatMap((manifest) => manifest.models),
});
const ready = createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
  values: Object.fromEntries(WITH_NAMES.map((manifest) => [manifest.switch.setting, true])),
});
const DS_NAMES_API = createApiClient({
  fetch: async (input, init) => {
    await ready;
    return box.fetch(input, init);
  },
});

/** What each card holds: a thing of one module and one that was deleted, and what is wrong without it. */
const EXAMPLES: Readonly<
  Record<
    NamedKind,
    { held: FilterCondition; why: string; title: string; broken: string; whyNot: string }
  >
> = {
  list_match: {
    held: { kind: 'list_match', lists: ['list-staff', 'ds-gone'] },
    why: 'Every module’s lists in one card, each under its own name; a deleted one counted and kept.',
    title: 'What',
    broken: 'Kept as it is, saved unchanged: On a list',
    whyNot: 'A condition its module offers that nobody can see into, change or add.',
  },
  identity_match: {
    held: { kind: 'identity_match', identities: ['vehicle-van', 'ds-gone'] },
    why: 'People and vehicles in one card, each under its module’s own word; a deleted one counted and kept.',
    title: 'Person',
    broken: 'Person A, 3f9c27a1e0b4 (hidden)',
    whyNot:
      'Someone the reader may not see, given away by an id; and a card for people alone, so that a person and a car can never be one filter.',
  },
};

/** The card as the editor gives it. */
function Picked({ kind }: { kind: NamedKind }) {
  const { Card } = NAMED_CONDITIONS[kind];
  const [condition, setCondition] = useState(EXAMPLES[kind].held);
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

export function NamedConditionSpecimen({ kind }: { kind: NamedKind }) {
  const { why, title, broken, whyNot } = EXAMPLES[kind];
  return (
    <ApiContext value={DS_NAMES_API}>
      <DoDont
        good={{
          example: (
            <ModuleThingsProvider>
              <Picked kind={kind} />
            </ModuleThingsProvider>
          ),
          why,
        }}
        bad={{
          example: (
            <SettingGroup title={title}>
              <SettingNote>{broken}</SettingNote>
            </SettingGroup>
          ),
          why: whyNot,
        }}
      />
    </ApiContext>
  );
}
