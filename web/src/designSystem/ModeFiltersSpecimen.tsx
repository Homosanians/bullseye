import { useState } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { FilterConditions, SavedFilter, WeekSchedule } from '../api/types';
import { SegmentedControl } from '../components/SegmentedControl';
import { SettingGroup, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { WeekScheduleField } from '../components/WeekScheduleField';
import { ModeGroup } from '../filters/FilterFields';
import {
  ANY_PERSON_NAME,
  anyPersonConditions,
  PERIMETER_NAME,
  perimeterConditions,
} from '../filters/suggestedFilters';
import { ModeFiltersCard } from '../screens/settings/ModeFiltersCard';
import { DoDont } from './DoDont';

/*
 * Home and Away (modes plan, Task 3) on the design-system page: a filter's Mode card, and Settings ›
 * Modes' list of the filters that check the mode, drawn from made-up filters with no server.
 */

const made = (id: string, name: string, conditions: FilterConditions): SavedFilter => ({
  id,
  name,
  visibility: 'public',
  builtIn: null,
  ownerUserId: null,
  createdBy: 'ds',
  conditions,
  revision: 1,
  created: '2026-11-23T00:00:00Z',
  updated: '2026-11-23T00:00:00Z',
  hiddenCameras: 0,
});

/** The two filters Set up as suggested makes, so the card's foot says it is done. */
const DS_MODE_FILTERS = [
  made(
    'ds-perimeter',
    PERIMETER_NAME,
    perimeterConditions({ whole: ['ds-yard'], zoned: { 'ds-gate': ['ds-fence'] } }),
  ),
  made('ds-any-person', ANY_PERSON_NAME, anyPersonConditions()),
];

/** A box that lists the two made-up filters and nothing else. */
const DS_MODE_API = {
  listFilters: () => Promise.resolve({ filters: DS_MODE_FILTERS, others: [] }),
  getFilterPlaces: () => Promise.resolve([]),
} as unknown as ApiClient;

/**
 * A box with no suggested filter yet, two cameras, the Gate's Fence zone, and a Set up that only
 * waits: Set up as suggested's dialog drawn from made-up answers, making nothing.
 */
const DS_SUGGESTED_API = {
  listFilters: () => Promise.resolve({ filters: [], others: [] }),
  getFilterPlaces: () => Promise.resolve([]),
  listDevices: () =>
    Promise.resolve([
      { id: 'ds-gate', name: 'Gate', kind: 'camera' },
      { id: 'ds-yard', name: 'Yard', kind: 'camera' },
    ]),
  getZones: (id: string) =>
    Promise.resolve(
      id === 'ds-gate'
        ? [
            {
              id: 'ds-fence',
              name: 'Fence',
              kind: 'zone',
              points: [],
              labels: [],
              minBoxHeight: null,
              color: 'zone-1',
            },
          ]
        : [],
    ),
  setUpModesAsSuggested: () => new Promise(() => undefined),
  // A new server's event footage: kept by its share, the default.
  getSettings: () =>
    Promise.resolve({ revision: 1, values: [{ path: 'retention.event_mode', value: 'share' }] }),
} as unknown as ApiClient;

/** Settings › Modes: Set up as suggested, asked first, beside a switch that would hide it. */
export function SuggestedSetupSpecimen() {
  const [on, setOn] = useState(false);
  return (
    <DoDont
      stacked
      good={{
        example: (
          <ApiContext value={DS_SUGGESTED_API}>
            <ModeFiltersCard />
          </ApiContext>
        ),
        why: 'a secondary Set up as suggested that asks first (ConfirmDialog): it lists what it makes, needs the perimeter picked (CameraPlaces), Set up off until then with the reason on it, busy until Bullseye answers, the dialog closing on success. The matrix line under it.',
      }}
      bad={{
        example: (
          <SettingGroup title="Filters that check the mode">
            <SettingRow label="Suggested Home and Away" note="Notifies at night from every camera.">
              <Switch label="Suggested Home and Away" hideLabel checked={on} onChange={setOn} />
            </SettingRow>
          </SettingGroup>
        ),
        why: 'a hidden switch: nothing to edit or delete, the perimeter guessed as every camera, and no word of the filters it makes (owner’s O3).',
      }}
    />
  );
}

/** Evenings painted, as a Mode drawn as hours would look. */
const EVENINGS: WeekSchedule = Array.from({ length: 7 }, () =>
  Array.from({ length: 24 }, (_, hour) => (hour >= 18 ? '1' : '0')).join(''),
);

/** The filter editor's Mode card beside the mode drawn as hours. */
export function ModeConditionSpecimen() {
  const [modes, setModes] = useState<string[]>(['away']);
  return (
    <DoDont
      stacked
      good={{
        example: <ModeGroup modes={modes} onChange={setModes} />,
        why: 'Mode after the Schedule: a tick per mode under All modes, Any or Any of these on the title line; nothing ticked is any mode. It matches the mode the event started in.',
      }}
      bad={{
        example: (
          <SettingGroup title="Mode">
            <WeekScheduleField value={EVENINGS} onChange={() => undefined} />
          </SettingGroup>
        ),
        why: 'Mode drawn as hours: hours are the Schedule card’s, and the mode is a fact of the event, set by the top bar or the schedule in Settings › Modes.',
      }}
    />
  );
}

/** Settings › Modes: the filters that check the mode, read-only links to their editor. */
export function ModeFiltersSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <ApiContext value={DS_MODE_API}>
            <ModeFiltersCard />
          </ApiContext>
        ),
        why: 'a read-only list, each filter a link to its editor on Events (ActionLinks); an EmptyState when none checks the mode.',
      }}
      bad={{
        example: (
          <SettingGroup title="Filters that check the mode">
            {DS_MODE_FILTERS.map((filter) => (
              <SegmentedControl
                key={filter.id}
                label={filter.name}
                options={[
                  { value: 'home', label: `${filter.name}: Home` },
                  { value: 'away', label: 'Away' },
                ]}
                value={filter.id === 'ds-any-person' ? 'away' : 'home'}
                onChange={() => undefined}
              />
            ))}
          </SettingGroup>
        ),
        why: 'a filter’s mode edited here: the filter is edited in one place, its editor, and a second copy of its conditions drifts.',
      }}
    />
  );
}
