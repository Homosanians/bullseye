import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import type { SettingData } from '../api/types';
import { stubNoRoomInline, stubViewportWidth } from '../test/viewport';
import { gridOf, type GridStrategy } from './settings/retentionGrid';
import { cellNumbers, keptEstimates } from './settings/retentionNumbers';
import { RetentionGrid } from './settings/RetentionGridView';
import { useRetentionGridEdit, type RetentionGridEditReport } from './settings/retentionGridEdit';

/*
 * The grid's edit contract (PR 527 review): the grid the person made is held while a cell has a
 * problem, so the cells show it; the screen gets the drafts from the saved grid, none while blocked
 * (no stale draft), and keeps Save off while blocked. A two-step change under Fixed days (the event
 * row to Up to, high quality past low quality) passes through a refused grid and ends valid.
 */

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

type Values = Record<string, SettingData | null>;

/** A screen as Task 6 wires it: saved values, the grid's drafts in place of its paths, a Save. */
function Screen({
  values,
  strategy,
  onEdit,
}: {
  values: Values;
  strategy: GridStrategy;
  onEdit: (report: RetentionGridEditReport) => void;
}) {
  const [drafts, setDrafts] = useState<ReadonlyMap<string, SettingData | null>>(new Map());
  const saved = gridOf((path) => values[path] ?? null, strategy);
  const drafted = gridOf(
    (path) => (drafts.has(path) ? (drafts.get(path) ?? null) : (values[path] ?? null)),
    strategy,
  );
  const edit = useRetentionGridEdit({
    saved,
    drafted,
    onEdit: (report) => {
      // The grid's paths take exactly the drafts reported: none while blocked.
      setDrafts(new Map(report.drafts));
      onEdit(report);
    },
  });
  return (
    <>
      <RetentionGrid
        grid={edit.grid}
        estimates={keptEstimates(
          edit.grid,
          cellNumbers(
            edit.grid,
            {
              mode: 'share',
              main: { regular: 4, regularOff: 4, events: 7 },
              sub: { regular: 14, regularOff: 14, events: 14 },
            },
            { regular: { high: 1, low: 2 }, events: { high: 3, low: 3 } },
            null,
          ),
        )}
        presets={strategy === 'space'}
        onChange={edit.change}
        custom={edit.custom}
      />
      <button type="button" disabled={edit.blocked || drafts.size === 0}>
        Save
      </button>
    </>
  );
}

const cell = (name: RegExp) => screen.getByRole('button', { name });
const save = () => screen.getByRole('button', { name: 'Save' });
const last = (spy: ReturnType<typeof vi.fn>) => spy.mock.lastCall?.[0] as RetentionGridEditReport;

async function openCell(user: ReturnType<typeof userEvent.setup>, name: string) {
  await user.click(cell(new RegExp(`^${name}`)));
  return screen.getByRole('dialog', { name });
}

test('clearing a field after an edit leaves no stale draft and blocks Save', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const onEdit = vi.fn();
  render(
    <Screen
      values={{ 'retention.cap_regular_hq': 12, 'retention.event_mode': 'share' }}
      strategy="space"
      onEdit={onEdit}
    />,
  );
  expect(save()).toBeDisabled();
  const dialog = await openCell(user, 'Continuous, high quality');
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '24');
  expect(last(onEdit)).toMatchObject({
    blocked: false,
    drafts: [['retention.cap_regular_hq', 24]],
  });
  expect(save()).toBeEnabled();

  await user.clear(field);
  // The cell shows what was typed, not the 24 h drafted before; nothing stays drafted; Save is off.
  expect(last(onEdit)).toMatchObject({ blocked: true, drafts: [] });
  expect(save()).toBeDisabled();
  await user.keyboard('{Escape}');
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 0 h');
  expect(cell(/^Continuous, high quality/)).toHaveAccessibleDescription(
    'Continuous, high quality: Up to 0 h is not a cap; choose As space allows',
  );
});

test('under Fixed days the event row turns to Up to one cell at a time and unblocks once both are set', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const onEdit = vi.fn();
  render(
    <Screen
      values={{
        'retention.total_days': 30,
        'retention.event_mode': 'share',
        'retention.event_quality': 'split',
      }}
      strategy="days"
      onEdit={onEdit}
    />,
  );
  let dialog = await openCell(user, 'Events, high quality');
  await user.click(within(dialog).getByRole('radio', { name: 'Up to' }));
  await user.keyboard('{Escape}');
  // Half way the row mixes Up to and As space allows: refused, held, Save off, and still editable.
  expect(last(onEdit).blocked).toBe(true);
  expect(cell(/^Events, high quality/)).toHaveTextContent('Up to 7 days');
  expect(save()).toBeDisabled();

  dialog = await openCell(user, 'Events, low quality');
  await user.click(within(dialog).getByRole('radio', { name: 'Up to' }));
  await user.keyboard('{Escape}');
  expect(last(onEdit).blocked).toBe(false);
  expect(last(onEdit).drafts).toEqual(
    expect.arrayContaining([
      ['retention.event_mode', 'days'],
      ['retention.event_hq_days', 7],
      ['retention.event_lq_days', 7],
    ]),
  );
  expect(save()).toBeEnabled();
  expect(screen.queryByText(/is not a cap|Under Fixed days/)).not.toBeInTheDocument();
});

test('lengthening high quality past low quality, then low quality, ends valid', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const onEdit = vi.fn();
  render(
    <Screen
      values={{ 'retention.total_days': 10, 'retention.tiered': false }}
      strategy="days"
      onEdit={onEdit}
    />,
  );
  let dialog = await openCell(user, 'Continuous, high quality');
  let field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '12');
  await user.keyboard('{Escape}');
  expect(last(onEdit).blocked).toBe(true);
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 12 days');
  expect(save()).toBeDisabled();

  dialog = await openCell(user, 'Continuous, low quality');
  field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '14');
  await user.keyboard('{Escape}');
  expect(last(onEdit).blocked).toBe(false);
  expect(last(onEdit).drafts).toEqual(
    expect.arrayContaining([
      ['retention.total_days', 14],
      ['retention.tiered', true],
      ['retention.high_quality_days', 12],
    ]),
  );
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 12 days');
  expect(cell(/^Continuous, low quality/)).toHaveTextContent('Up to 14 days');
  expect(save()).toBeEnabled();
});

/*
 * Custom is a choice that puts the person's own grid back: the last Custom grid of this visit,
 * the saved one when it was Custom, else the last edit that left the grid Custom.
 */
const preset = (name: string) =>
  within(screen.getByRole('radiogroup', { name: 'Preset' })).getByRole('radio', { name });

test('a Custom grid, then Saver, then Custom puts the custom cells back', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const onEdit = vi.fn();
  render(
    <Screen
      values={{ 'retention.cap_regular_hq': 6, 'retention.event_mode': 'share' }}
      strategy="space"
      onEdit={onEdit}
    />,
  );
  expect(preset('Custom')).toBeChecked();
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 6 h');

  await user.click(preset('Saver'));
  expect(preset('Saver')).toBeChecked();
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 12 h');
  expect(preset('Custom')).toBeEnabled();

  await user.click(preset('Custom'));
  expect(preset('Custom')).toBeChecked();
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 6 h');
  expect(cell(/^Events, high quality/)).toHaveTextContent('As space allows');
  // Back to the saved grid: nothing is left to save.
  expect(last(onEdit)).toMatchObject({ blocked: false, drafts: [] });
  expect(save()).toBeDisabled();
});

test('opened on Standard, Custom is off; after an edit and Standard, Custom puts the edit back', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  render(<Screen values={{}} strategy="space" onEdit={vi.fn()} />);
  expect(preset('Standard')).toBeChecked();
  // Nothing of the person's own to put back yet.
  expect(preset('Custom')).toBeDisabled();

  const dialog = await openCell(user, 'Continuous, high quality');
  await user.click(within(dialog).getByRole('radio', { name: 'Up to' }));
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '30');
  await user.keyboard('{Escape}');
  expect(preset('Custom')).toBeChecked();
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 30 days');

  await user.click(preset('Standard'));
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('As space allows');
  await user.click(preset('Custom'));
  expect(preset('Custom')).toBeChecked();
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 30 days');
});

test('on a wide window, clearing a row amount in place says the problem under the row and blocks Save', async () => {
  // The inline path: the rules and the amount are in the row, no popover.
  stubViewportWidth(1440);
  const user = userEvent.setup();
  const onEdit = vi.fn();
  render(
    <Screen
      values={{ 'retention.cap_regular_hq': 12, 'retention.event_mode': 'share' }}
      strategy="space"
      onEdit={onEdit}
    />,
  );
  const field = screen.getByRole('spinbutton', { name: 'Continuous, high quality, up to' });
  await user.clear(field);
  await user.type(field, '24');
  expect(save()).toBeEnabled();
  await user.clear(field);
  expect(last(onEdit)).toMatchObject({ blocked: true, drafts: [] });
  expect(save()).toBeDisabled();
  const problem = 'Continuous, high quality: Up to 0 h is not a cap; choose As space allows';
  expect(screen.getByText(problem)).toBeVisible();
  expect(field).toHaveAccessibleDescription(problem);
  expect(screen.queryByRole('dialog')).toBeNull();
});
