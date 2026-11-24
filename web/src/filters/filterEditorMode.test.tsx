import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterCondition, SavedFilter } from '../api/types';
import { AsAdmin } from '../test/asAdmin';
import { FilterEditor } from './FilterEditor';
import { modesOf, withModes } from './filterDraft';

vi.setConfig({ testTimeout: 20_000 });

/** The mock box, with each filter save it was sent. */
async function openGate(extra: FilterCondition[] = []) {
  const plane = createMockControlPlane(Date.now());
  const saved: { conditions?: { all: FilterCondition[] } }[] = [];
  const api = createApiClient({
    fetch: (input, init) => {
      if (
        init?.method === 'PUT' &&
        /\/filters\/[^/]+$/.test(input) &&
        typeof init.body === 'string'
      ) {
        saved.push(JSON.parse(init.body) as { conditions?: { all: FilterCondition[] } });
      }
      return plane.fetch(input, init);
    },
  });
  const listed = (await api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!listed) throw new Error('no Gate filter');
  const gate: SavedFilter =
    extra.length === 0 || listed.conditions === null
      ? listed
      : {
          ...listed,
          conditions: { ...listed.conditions, all: [...listed.conditions.all, ...extra] },
        };
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <FilterEditor
          filter={gate}
          cameras={[{ id: 'gate', name: 'Gate' }]}
          search={{ cameras: [], sources: [], types: [] }}
          onSavedAs={vi.fn()}
          onChanged={vi.fn()}
          onDeleted={vi.fn()}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { saved, user: userEvent.setup() };
}

const modeCard = () => screen.findByRole('region', { name: 'Mode' });

const lastModes = (saved: { conditions?: { all: FilterCondition[] } }[]) =>
  saved.at(-1)?.conditions?.all.filter((one) => one.kind === 'mode');

test('ticks Away', async () => {
  const { saved, user } = await openGate();
  const card = await modeCard();
  // None ticked is any mode, said on the title line.
  expect(within(card).getByText('Any')).toBeInTheDocument();
  await user.click(within(card).getByRole('checkbox', { name: 'Away' }));
  expect(within(card).getByText('Any of these')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(lastModes(saved)).toEqual([{ kind: 'mode', include: ['away'] }]);
  });
});

test('with none ticked there is no condition', async () => {
  const { saved, user } = await openGate([{ kind: 'mode', include: ['away'] }]);
  const card = await modeCard();
  expect(within(card).getByRole('checkbox', { name: 'Away' })).toBeChecked();
  expect(within(card).getByRole('checkbox', { name: 'Home' })).not.toBeChecked();
  await user.click(within(card).getByRole('checkbox', { name: 'Away' }));
  expect(within(card).getByText('Any')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(lastModes(saved)).toEqual([]);
  });
});

test('All ticks both modes, which is not the same as none: events from before modes match neither', async () => {
  const { saved, user } = await openGate();
  const card = await modeCard();
  await user.click(within(card).getByRole('checkbox', { name: 'All modes' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(lastModes(saved)).toEqual([{ kind: 'mode', include: ['home', 'away'] }]);
  });
});

test('the draft helpers: the first Mode condition read, written in place, dropped when empty', () => {
  const all: FilterCondition[] = [
    { kind: 'camera', include: ['gate'], leaveOut: [] },
    { kind: 'mode', include: ['home'] },
  ];
  expect(modesOf(all)).toEqual(['home']);
  expect(modesOf([])).toEqual([]);
  expect(withModes(all, ['away'])).toEqual([all[0], { kind: 'mode', include: ['away'] }]);
  expect(withModes(all, [])).toEqual([all[0]]);
  expect(withModes([all[0] as FilterCondition], ['away'])).toEqual([
    all[0],
    { kind: 'mode', include: ['away'] },
  ]);
});
