import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18next from 'i18next';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { english } from '../i18n/generated/english';
import { stubNoRoomInline, stubViewportWidth } from '../test/viewport';
import { presetGrid, type CellKey, type GridState } from './settings/retentionGrid';
import { cellNumbers, keptEstimates } from './settings/retentionNumbers';
import { RetentionGrid, type RetentionGridProps } from './settings/RetentionGridView';

/*
 * The retention grid component (retention grid plan, Task 5): four cells, each a button that opens
 * its rule in a popover on a desktop window, the presets above, the problem under the cell named
 * by the cell, and two stacked groups when the grid is narrower than a phone's row.
 */

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const CUSTOM: GridState = {
  strategy: 'space',
  regularKept: true,
  cells: {
    regularHigh: { kind: 'upTo', hours: 12 },
    regularLow: { kind: 'space' },
    eventHigh: { kind: 'upTo', hours: 168 },
    eventLow: { kind: 'apart' },
  },
};

/** The rows' numbers from the one source: 4 d of HQ and 14 d of LQ fit; 6 h, 2 d and events 3 d old. */
function estimatesOf(grid: GridState) {
  return keptEstimates(
    grid,
    cellNumbers(
      grid,
      {
        mode: 'share',
        main: { regular: 4, regularOff: 4, events: 7 },
        sub: { regular: 14, regularOff: 14, events: 14 },
      },
      { regular: { high: 0.25, low: 2 }, events: { high: 3, low: 3 } },
      null,
    ),
  );
}

/** The grid as a screen holds it: its state follows `onChange`, which the test also watches. */
function Harness({
  start,
  onChange,
  ...rest
}: Partial<Omit<RetentionGridProps, 'grid' | 'estimates' | 'onChange'>> & {
  start: GridState;
  onChange?: (next: GridState) => void;
}) {
  const [grid, setGrid] = useState(start);
  return (
    <RetentionGrid
      presets
      {...rest}
      grid={grid}
      estimates={estimatesOf(grid)}
      onChange={(next) => {
        onChange?.(next);
        setGrid(next);
      }}
    />
  );
}

const cell = (name: RegExp) => screen.getByRole('button', { name });
const lastGrid = (spy: ReturnType<typeof vi.fn>) => spy.mock.lastCall?.[0] as GridState;

test("shows each cell's rule and estimate", () => {
  render(<Harness start={CUSTOM} />);
  expect(cell(/^Continuous, high quality/)).toHaveAccessibleName(
    'Continuous, high quality: Up to 12 h, 6 h of up to 12 h',
  );
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 12 h');
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('6 h of up to 12 h');
  expect(cell(/^Continuous, low quality/)).toHaveAccessibleName(
    'Continuous, low quality: As space allows, 2 of 14 d',
  );
  expect(cell(/^Events, high quality/)).toHaveTextContent('Up to 7 days');
  expect(cell(/^Events, low quality/)).toHaveAccessibleName(
    'Events, low quality: Same as continuous',
  );
  // Each row names its cell (look C: rows, no column heads).
  // Under the Regular and Events subheadings each row is named by its quality alone; its button's name stays whole.
  expect(screen.getAllByText('High quality')).toHaveLength(2);
  expect(screen.getAllByText('Low quality')).toHaveLength(2);
  expect(screen.queryByText('Continuous, high quality')).toBeNull();
});

test("opens a popover with the cell's rules and saves an Up to of 12 h", async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={CUSTOM} onChange={onChange} />);
  const button = cell(/^Continuous, low quality/);
  expect(button).toHaveAttribute('aria-haspopup', 'dialog');
  await user.click(button);
  expect(button).toHaveAttribute('aria-expanded', 'true');
  const dialog = screen.getByRole('dialog', { name: 'Continuous, low quality' });
  // A popover by the cell on a desktop window, never a phone's sheet.
  expect(dialog).toHaveAttribute('data-popover');
  const rules = within(dialog).getByRole('radiogroup', { name: 'Rule' });
  expect(within(rules).getByRole('radio', { name: 'As space allows' })).toBeChecked();
  await user.click(within(rules).getByRole('radio', { name: 'Up to' }));
  expect(lastGrid(onChange).cells.regularLow.kind).toBe('upTo');

  await user.click(within(dialog).getByRole('combobox', { name: 'Up to unit' }));
  await user.click(within(dialog).getByRole('option', { name: 'hours' }));
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '12');
  expect(lastGrid(onChange).cells.regularLow).toEqual({ kind: 'upTo', hours: 12 });
  // The other cells keep their rules.
  expect(lastGrid(onChange).cells.regularHigh).toEqual({ kind: 'upTo', hours: 12 });
  expect(lastGrid(onChange).cells.eventLow).toEqual({ kind: 'apart' });

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(cell(/^Continuous, low quality/)).toHaveFocus();
  expect(cell(/^Continuous, low quality/)).toHaveTextContent('Up to 12 h');
});

test('below 1024 px of window the cell opens a sheet with Done', async () => {
  stubViewportWidth(768);
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(cell(/^Continuous, high quality/));
  const sheet = screen.getByRole('dialog', { name: 'Continuous, high quality' });
  expect(sheet).not.toHaveAttribute('data-popover');
  await user.click(within(sheet).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('the Regular and Events subheadings each carry an (i) tip saying what every rule does', async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(screen.getByRole('button', { name: 'More about Continuous' }));
  let tip = await screen.findByRole('tooltip');
  expect(tip).toHaveTextContent('As space allows: kept until the disk is full.');
  expect(tip).toHaveTextContent('Up to: deleted after this long, even with room left.');
  await user.keyboard('{Escape}');

  await user.click(screen.getByRole('button', { name: 'More about Events' }));
  tip = await screen.findByRole('tooltip');
  expect(tip).toHaveTextContent('Same as continuous: deleted with continuous footage.');
  expect(tip).toHaveTextContent('As space allows: kept after continuous footage is deleted.');
  expect(tip).toHaveTextContent('Up to: kept after continuous footage, at most this long.');
});

test('offers Same as continuous on event cells only', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(cell(/^Continuous, high quality/));
  let dialog = screen.getByRole('dialog', { name: 'Continuous, high quality' });
  expect(
    within(dialog).queryByRole('radio', { name: 'Same as continuous' }),
  ).not.toBeInTheDocument();
  expect(within(dialog).getByRole('radio', { name: 'Up to' })).toBeChecked();
  await user.keyboard('{Escape}');

  await user.click(cell(/^Events, low quality/));
  dialog = screen.getByRole('dialog', { name: 'Events, low quality' });
  expect(within(dialog).getByRole('radio', { name: 'Same as continuous' })).toBeChecked();
  expect(within(dialog).getByRole('radio', { name: 'As space allows' })).toBeInTheDocument();
});

test('under Fixed days a regular cell offers no As space allows', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const days: GridState = {
    strategy: 'days',
    regularKept: true,
    cells: {
      regularHigh: { kind: 'upTo', hours: 168 },
      regularLow: { kind: 'upTo', hours: 720 },
      eventHigh: { kind: 'apart' },
      eventLow: { kind: 'apart' },
    },
  };
  render(<Harness start={days} presets={false} />);
  await user.click(cell(/^Continuous, low quality/));
  const dialog = screen.getByRole('dialog', { name: 'Continuous, low quality' });
  expect(within(dialog).queryByRole('radio', { name: 'As space allows' })).not.toBeInTheDocument();
  await user.keyboard('{Escape}');
  // With both event cells kept with the regular footage, they stay pressable: the only way back.
  await user.click(cell(/^Events, high quality/));
  expect(screen.getByRole('dialog', { name: 'Events, high quality' })).toBeInTheDocument();
});

test('picks a preset and shows Custom after an edit', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={presetGrid('standard')} onChange={onChange} />);
  const presets = screen.getByRole('radiogroup', { name: 'Preset' });
  expect(within(presets).getByRole('radio', { name: 'Standard' })).toBeChecked();
  // With no grid of the person's own to put back, Custom cannot be pressed.
  expect(within(presets).getByRole('radio', { name: 'Custom' })).toBeDisabled();

  await user.click(within(presets).getByRole('radio', { name: 'Saver' }));
  expect(lastGrid(onChange).cells).toEqual(presetGrid('saver').cells);
  expect(within(presets).getByRole('radio', { name: 'Saver' })).toBeChecked();
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Up to 12 h');

  await user.click(cell(/^Continuous, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Continuous, high quality' });
  await user.click(within(dialog).getByRole('radio', { name: 'As space allows' }));
  await user.keyboard('{Escape}');
  expect(within(presets).getByRole('radio', { name: 'Custom' })).toBeChecked();

  await user.click(within(presets).getByRole('radio', { name: 'Events only' }));
  expect(lastGrid(onChange).regularKept).toBe(false);
  expect(cell(/^Continuous, high quality/)).toHaveTextContent('Not kept (events only)');
});

test('hides the presets when presets is false', () => {
  render(<Harness start={CUSTOM} presets={false} />);
  expect(screen.queryByRole('radiogroup', { name: 'Preset' })).not.toBeInTheDocument();
  expect(cell(/^Continuous, high quality/)).toBeInTheDocument();
});

test('the Kept switch turns regular footage off and on', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={CUSTOM} onChange={onChange} />);
  // Its name starts with the word on screen (WCAG 2.5.3), then says what is kept.
  const kept = screen.getByRole('switch', { name: 'Kept, continuous footage' });
  expect(kept).toBeChecked();
  await user.click(kept);
  expect(lastGrid(onChange).regularKept).toBe(false);
  expect(screen.getAllByText('Not kept (events only)')).toHaveLength(2);
  await user.click(kept);
  expect(lastGrid(onChange).regularKept).toBe(true);
  expect(lastGrid(onChange).cells.regularHigh).toEqual({ kind: 'upTo', hours: 12 });
});

test('with Kept off, a regular cell that has a problem still says it as text', () => {
  const off: GridState = {
    ...CUSTOM,
    regularKept: false,
    cells: { ...CUSTOM.cells, regularHigh: { kind: 'upTo', hours: 0 } },
  };
  render(<Harness start={off} />);
  expect(
    screen.getByText('Continuous, high quality: Up to 0 h is not a cap; choose As space allows'),
  ).toBeVisible();
  // The cell is not pressed while regular footage is not kept, but it is still described by its problem.
  expect(cell(/^Continuous, high quality/)).toHaveAccessibleDescription(
    'Continuous, high quality: Up to 0 h is not a cap; choose As space allows',
  );
});

test('the problem in the editor describes its field', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(cell(/^Continuous, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Continuous, high quality' });
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '0');
  expect(field).toHaveAccessibleDescription('Up to 0 h is not a cap; choose As space allows');
});

test('shows the reset on an overridden cell and calls onReset', async () => {
  const user = userEvent.setup();
  const onReset = vi.fn<(key: CellKey) => void>();
  render(<Harness start={CUSTOM} marks={{ eventHigh: { overridden: true } }} onReset={onReset} />);
  const resets = screen.getAllByRole('button', { name: /^Use the global value/ });
  expect(resets).toHaveLength(1);
  expect(resets[0]).toHaveAccessibleName('Use the global value for Events, high quality');
  await user.click(resets[0] as HTMLElement);
  expect(onReset).toHaveBeenCalledWith('eventHigh');
});

test('names the cell in its error', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} marks={{ eventLow: { error: 'Bullseye refused this value' } }} />);
  // A problem the screen passes (Bullseye's refusal) is said under the cell, named by it.
  expect(cell(/^Events, low quality/)).toHaveAccessibleDescription(
    'Events, low quality: Bullseye refused this value',
  );
  expect(cell(/^Events, low quality/)).toHaveAttribute('data-invalid');
  expect(cell(/^Continuous, high quality/)).not.toHaveAttribute('data-invalid');

  // The grid's own validation names the cell too, under the cell and in its popover.
  await user.click(cell(/^Continuous, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Continuous, high quality' });
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '0');
  expect(within(dialog).getByText('Up to 0 h is not a cap; choose As space allows')).toBeVisible();
  await user.keyboard('{Escape}');
  expect(cell(/^Continuous, high quality/)).toHaveAccessibleDescription(
    'Continuous, high quality: Up to 0 h is not a cap; choose As space allows',
  );
});

test('Regular and Events are quiet subheadings over their two rows; Kept sits on the Regular one', () => {
  render(<Harness start={CUSTOM} />);
  const regular = screen.getByRole('group', { name: 'Continuous' });
  const events = screen.getByRole('group', { name: 'Events' });
  expect(within(regular).getAllByRole('button', { name: /quality:/ })).toHaveLength(2);
  expect(
    within(regular).getByRole('switch', { name: 'Kept, continuous footage' }),
  ).toBeInTheDocument();
  expect(
    within(events).getAllByRole('button', { name: /^Events, (high|low) quality:/ }),
  ).toHaveLength(2);
  // The subheading is not a data row: it opens nothing.
  expect(within(regular).queryByRole('button', { name: /^Continuous$/ })).toBeNull();
});

test('the preset control says in its tip what Custom does and why it can be off', () => {
  render(<Harness start={CUSTOM} />);
  expect(screen.getByRole('button', { name: 'More about Preset' })).toBeInTheDocument();
  expect(english.core.retentionGrid.presetInfo).toMatch(/until you make your own rows/);
});

test('Custom with nothing to put back looks disabled: the grid restyles no unselected disabled option', () => {
  // An off Custom that read as pressable and did nothing. SegmentedControl's own
  // disabled look (placeholder colour, default cursor) must reach it; it stays in place, never hidden.
  const rules = readFileSync(join(__dirname, 'settings/RetentionGridView.module.css'), 'utf8');
  expect(rules).not.toMatch(/input:disabled\):not\(:has\(input:checked\)\)/);
  expect(rules).not.toMatch(/never looks disabled/);
  render(<Harness start={presetGrid('standard')} />);
  const custom = within(screen.getByRole('radiogroup', { name: 'Preset' })).getByRole('radio', {
    name: 'Custom',
  });
  expect(custom).toBeVisible();
  expect(custom).toBeDisabled();
});

test('is rows at every width: Regular with Kept, then the four cells, never a 2×2 grid', () => {
  // Look C (Task 7): the outlined 2×2 grid is gone; a wide container draws the same rows.
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-retention-grid') ? 560 : 0;
  });
  render(<Harness start={CUSTOM} />);
  const kept = screen.getByRole('group', { name: 'Kept footage' });
  expect(kept).toHaveAttribute('data-layout', 'rows');
  expect(
    within(kept).getByRole('switch', { name: 'Kept, continuous footage' }),
  ).toBeInTheDocument();
  expect(within(kept).getAllByRole('button', { name: /quality:/ })).toHaveLength(4);
  expect(within(kept).getByRole('button', { name: /^Continuous, high quality/ })).toHaveTextContent(
    'High quality',
  );
});

test('has no "·" and no "the box" in its text', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const { container } = render(
    <Harness
      start={CUSTOM}
      marks={{ regularHigh: { overridden: true } }}
      onReset={() => undefined}
    />,
  );
  await user.click(cell(/^Events, high quality/));
  const words = `${container.textContent} ${document.body.textContent}`;
  expect(words).not.toMatch(/·|the box/i);
  const strings = JSON.stringify(english.core.retentionGrid);
  expect(strings).not.toMatch(/·|the box/i);
  expect(i18next.t('retentionGrid.kept')).toBe('Kept');
});
