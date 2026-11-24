import { useState } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { SavedFilter, WeekSchedule } from '../api/types';
import { SegmentedControl } from '../components/SegmentedControl';
import { SettingGroup } from '../components/SettingRow';
import { WeekScheduleField } from '../components/WeekScheduleField';
import { ModeGroup } from '../filters/FilterFields';
import { ModeFiltersCard } from '../screens/settings/ModeFiltersCard';
import { DoDont } from './DoDont';

/*
 * Home and Away (modes plan, Task 3) on the design-system page: a filter's Mode card, and Settings ›
 * Modes' list of the filters that check the mode, drawn from made-up filters with no server.
 */

const made = (id: string, name: string, include: string[]): SavedFilter => ({
  id,
  name,
  visibility: 'public',
  builtIn: null,
  ownerUserId: null,
  createdBy: 'ds',
  conditions: { version: 1, all: [{ kind: 'mode', include }] },
  revision: 1,
  created: '2026-11-23T00:00:00Z',
  updated: '2026-11-23T00:00:00Z',
  hiddenCameras: 0,
});

const DS_MODE_FILTERS = [
  made('ds-perimeter', 'Perimeter at night', ['home']),
  made('ds-any-person', 'Any person', ['away']),
];

/** A box that lists the two made-up filters and nothing else. */
const DS_MODE_API = {
  listFilters: () => Promise.resolve({ filters: DS_MODE_FILTERS, others: [] }),
  getFilterPlaces: () => Promise.resolve([]),
} as unknown as ApiClient;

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
