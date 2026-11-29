import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { FilterConditions, SavedFilter, Zone } from '../../api/types';
import { placesOf } from '../../filters/places';
import {
  anyPersonConditions,
  findSuggested,
  perimeterConditions,
} from '../../filters/suggestedFilters';
import { ModeFiltersCard } from './ModeFiltersCard';

function filter(id: string, name: string, conditions: FilterConditions): SavedFilter {
  return {
    id,
    name,
    visibility: 'public',
    builtIn: null,
    ownerUserId: null,
    createdBy: 'you',
    conditions,
    revision: 1,
    created: '2026-11-24T00:00:00Z',
    updated: '2026-11-24T00:00:00Z',
    hiddenCameras: 0,
  };
}

const fence: Zone = {
  id: 'zone-fence',
  name: 'Fence',
  kind: 'zone',
  points: [],
  labels: [],
  minBoxHeight: null,
  color: 'zone-1',
};

const MADE = [
  filter('f-night', 'Perimeter at night', perimeterConditions({ whole: ['yard'], zoned: {} })),
  filter('f-person', 'Any person', anyPersonConditions()),
];

/** The global layer's event footage settings: kept by its share by default, as on a new server. */
const footage = (mode: string, hq = 30, lq = 30) => ({
  revision: 1,
  values: [
    { path: 'retention.event_mode', value: mode },
    { path: 'retention.event_hq_days', value: hq },
    { path: 'retention.event_lq_days', value: lq },
  ],
});

function show({
  filters = [] as SavedFilter[],
  setUp = vi.fn(() => Promise.resolve({ filterIds: ['f-night', 'f-person'], already: false })),
  settings = footage('share'),
} = {}) {
  let listed = filters;
  const api = {
    getSettings: vi.fn(() => Promise.resolve(settings)),
    listFilters: vi.fn(() => Promise.resolve({ filters: listed, others: [] })),
    getFilterPlaces: vi.fn(() => Promise.resolve([])),
    listDevices: vi.fn(() =>
      Promise.resolve([
        { id: 'gate', name: 'Gate', kind: 'camera' },
        { id: 'yard', name: 'Yard', kind: 'camera' },
      ]),
    ),
    getZones: vi.fn((id: string) => Promise.resolve(id === 'gate' ? [fence] : [])),
    getModeSettings: vi.fn((mode: string) => Promise.resolve({ mode, values: {} })),
    setUpModesAsSuggested: vi.fn((...args: unknown[]) =>
      (setUp as (...a: unknown[]) => Promise<unknown>)(...args).then((answer) => {
        listed = MADE;
        return answer;
      }),
    ),
  };
  render(
    <ApiContext value={api as unknown as ApiClient}>
      <ModeFiltersCard />
    </ApiContext>,
  );
  return api;
}

test('asks first and needs zones', async () => {
  const user = userEvent.setup();
  const api = show();

  await user.click(await screen.findByRole('button', { name: 'Set up as suggested' }));
  const dialog = screen.getByRole('dialog', { name: 'Set up as suggested' });
  // It says what it makes before it makes anything.
  expect(within(dialog).getByText(/Perimeter at night/)).toBeInTheDocument();
  expect(within(dialog).getByText(/Any person/)).toBeInTheDocument();
  expect(within(dialog).getByText(/22:00 to 07:00/)).toBeInTheDocument();
  expect(dialog.textContent).not.toContain('·');
  // The perimeter is never guessed: Set up waits for a pick.
  const setUp = within(dialog).getByRole('button', { name: 'Set up' });
  expect(setUp).toBeDisabled();
  expect(api.setUpModesAsSuggested).not.toHaveBeenCalled();

  await user.click(await within(dialog).findByRole('checkbox', { name: 'Yard' }));
  expect(setUp).toBeEnabled();
  await user.click(setUp);

  expect(api.setUpModesAsSuggested).toHaveBeenCalledWith({ whole: ['yard'], zoned: {} });
  // On success the dialog closes and the list shows both links.
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  const links = await screen.findByRole('group', { name: 'Filters that check the mode' });
  await within(links).findByRole('link', { name: 'Perimeter at night' });
  expect(within(links).getByRole('link', { name: 'Any person' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Set up as suggested' })).toBeNull();
  // Automatic autotrack per mode is read again, so its card shows what the setup set.
  await waitFor(() => {
    // Once for each mode as the card came, and again after the setup.
    expect(api.getModeSettings).toHaveBeenCalledTimes(4);
  });
});

test('set up already: says so and opens no dialog', async () => {
  show({ filters: MADE });

  expect(await screen.findByText(/Set up as suggested is done/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Set up as suggested' })).toBeNull();
  expect(screen.getByText(/delete them to undo it/i)).toBeInTheDocument();
});

test('a refusal stays on the Set up button and the dialog stays open', async () => {
  const user = userEvent.setup();
  show({
    setUp: vi.fn(() =>
      Promise.reject(
        new ApiError({
          type: 'about:blank',
          title: 'Not set up',
          status: 409,
          detail: 'A filter of that name is there.',
        }),
      ),
    ),
  });

  await user.click(await screen.findByRole('button', { name: 'Set up as suggested' }));
  const dialog = screen.getByRole('dialog', { name: 'Set up as suggested' });
  await user.click(await within(dialog).findByRole('checkbox', { name: 'Yard' }));
  await user.click(within(dialog).getByRole('button', { name: 'Set up' }));

  await waitFor(() => {
    expect(within(dialog).getByRole('button', { name: 'Set up' })).toHaveAttribute(
      'aria-description',
      'A filter of that name is there.',
    );
  });
  expect(screen.getByRole('dialog', { name: 'Set up as suggested' })).toBeInTheDocument();
});

test('cameras that could not be read say so with Try again, and only cameras are offered', async () => {
  const user = userEvent.setup();
  const api = show();
  api.listDevices
    .mockImplementationOnce(() => Promise.reject(new Error('down')))
    .mockImplementationOnce(() =>
      Promise.resolve([
        { id: 'yard', name: 'Yard', kind: 'camera' },
        { id: 'nvr', name: 'Recorder', kind: 'nvr' },
      ]),
    );

  await user.click(await screen.findByRole('button', { name: 'Set up as suggested' }));
  const dialog = screen.getByRole('dialog', { name: 'Set up as suggested' });
  expect(await within(dialog).findByText('The cameras could not be read')).toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Try again' }));

  expect(await within(dialog).findByRole('checkbox', { name: 'Yard' })).toBeInTheDocument();
  expect(within(dialog).queryByRole('checkbox', { name: 'Recorder' })).toBeNull();
});

test('with event footage Same as continuous, it says nothing is kept longer and links to Retention', async () => {
  const user = userEvent.setup();
  show({ settings: footage('off') });

  await user.click(await screen.findByRole('button', { name: 'Set up as suggested' }));
  const dialog = screen.getByRole('dialog', { name: 'Set up as suggested' });
  expect(
    await within(dialog).findByText(
      /Event footage is Same as continuous, so nothing is kept longer/,
    ),
  ).toBeInTheDocument();
  expect(within(dialog).getByText(/each camera's settings say how long/)).toBeInTheDocument();
  expect(within(dialog).getByRole('link', { name: 'Storage & Retention' })).toHaveAttribute(
    'href',
    expect.stringContaining('storage/retention') as string,
  );
});

test('with event footage kept for fixed days, it says the days', async () => {
  const user = userEvent.setup();
  show({ settings: footage('days', 30, 7) });

  await user.click(await screen.findByRole('button', { name: 'Set up as suggested' }));
  const dialog = screen.getByRole('dialog', { name: 'Set up as suggested' });
  expect(
    await within(dialog).findByText(/30 days in high quality and 7 in low quality/),
  ).toBeInTheDocument();
  expect(within(dialog).queryByText(/nothing is kept longer/)).toBeNull();
});

test('the matrix line: the notification rows are not changed by modes', async () => {
  show();
  expect(await screen.findByText(/notification matrix/i)).toBeInTheDocument();
});

test('the perimeter is stored as the filter editor’s places, never a separate zone condition', () => {
  const made = perimeterConditions({ whole: ['yard'], zoned: { gate: ['zone-fence'] } });
  const { places, legacyZones } = placesOf(made.all);
  expect(legacyZones).toBe(0);
  expect(places.whole).toEqual(['yard']);
  expect(places.zoned).toEqual({ gate: ['zone-fence'] });
  expect(made.all[1]).toEqual({
    kind: 'time',
    days: Array.from({ length: 7 }, () => '111111100000000000000011'),
  });
});

test('found again by conditions alone: a renamed one is found, another filter of that name is not', () => {
  const renamed = filter('f2', 'Someone while we are out', anyPersonConditions());
  const other = filter('f3', 'Any person', {
    version: 1,
    all: [{ kind: 'label', include: ['person'], leaveOut: [] }],
  });
  const fence = filter(
    'f4',
    'Fence at night',
    perimeterConditions({ whole: [], zoned: { gate: ['zone-fence'] } }),
  );
  expect(findSuggested([other, renamed]).anyPerson?.id).toBe('f2');
  expect(findSuggested([other]).anyPerson).toBeNull();
  expect(findSuggested([fence]).perimeter?.id).toBe('f4');
  expect(findSuggested(MADE).perimeter?.id).toBe('f-night');
});
