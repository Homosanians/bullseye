import { render, screen, waitFor, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { FilterColumn } from './FilterColumn';
import { useFilters } from './useFilters';

function Column() {
  const filters = useFilters();
  return (
    <FilterColumn
      filters={filters}
      choice="all"
      onChoose={() => undefined}
      editor={null}
      cameraName={(id) => id}
    />
  );
}

test("a module's filters stand in its own named group, apart from the ones people made", async () => {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  await api.createFilter({ name: 'Family', visibility: 'public' });
  // A person's filter of the same name is no hindrance: each has its own group.
  await api.createPlateList({ name: 'Family' });

  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <Column />
      </AsAdmin>
    </ApiContext>,
  );

  const nav = screen.getByRole('navigation', { name: 'Filters' });
  const plates = await within(nav).findByRole('list', { name: 'Plate lists' });
  expect(within(plates).getAllByRole('listitem')).toHaveLength(1);
  expect(within(plates).getByRole('button', { name: /^Family/ })).toBeInTheDocument();
  expect(
    within(within(nav).getByRole('list', { name: 'Shared' })).getByRole('button', {
      name: /^Family/,
    }),
  ).toBeInTheDocument();
  // Each group says whose it is, System aside: its two rows say it themselves.
  expect(
    within(nav)
      .getAllByRole('heading')
      .map((one) => one.textContent),
  ).toEqual(['Shared', 'Plate lists']);
});

test('a filter whose events I may not read has no number beside it, and the others keep theirs', async () => {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  const hidden = await api.createFilter({ name: 'Plates seen', visibility: 'public' });
  await api.createFilter({ name: 'Counted', visibility: 'public' });
  const summary = await api.getFilterSummary();
  api.getFilterSummary = () =>
    Promise.resolve(
      summary.map((row) => (row.filterId === hidden.id ? { ...row, count: null } : row)),
    );
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <Column />
      </AsAdmin>
    </ApiContext>,
  );

  await waitFor(() => {
    expect(screen.getByRole('button', { name: /^Counted/ })).toHaveAccessibleName(
      /\d\s*in the last 24 h/,
    );
  });
  expect(screen.getByRole('button', { name: /^Plates seen/ })).not.toHaveAccessibleName(/24 h|\d/);
});
