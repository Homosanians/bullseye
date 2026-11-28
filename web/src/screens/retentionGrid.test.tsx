import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18next from 'i18next';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { english } from '../i18n/generated/english';
import { stubViewportWidth } from '../test/viewport';
import { cellEstimates, presetGrid, type CellKey, type GridState } from './settings/retentionGrid';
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

function estimatesOf(grid: GridState) {
  return cellEstimates(grid, { high: 4, low: 14 }, { high: 7, low: null }, null);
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
  expect(cell(/^Regular, high quality/)).toHaveAccessibleName(
    'Regular, high quality: Up to 12 h, Room for about 4 days',
  );
  expect(cell(/^Regular, high quality/)).toHaveTextContent('Up to 12 h');
  expect(cell(/^Regular, high quality/)).toHaveTextContent('Room for about 4 days');
  expect(cell(/^Regular, low quality/)).toHaveAccessibleName(
    'Regular, low quality: As space allows, ≈ 14 days',
  );
  expect(cell(/^Events, high quality/)).toHaveTextContent('Up to 7 days');
  expect(cell(/^Events, low quality/)).toHaveAccessibleName(
    'Events, low quality: Not kept apart, Same as regular',
  );
  // The heads name the columns and rows.
  for (const head of ['High quality', 'Low quality', 'Regular', 'Events']) {
    expect(screen.getAllByText(head).length).toBeGreaterThan(0);
  }
});

test("opens a popover with the cell's rules and saves an Up to of 12 h", async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={CUSTOM} onChange={onChange} />);
  const button = cell(/^Regular, low quality/);
  expect(button).toHaveAttribute('aria-haspopup', 'dialog');
  await user.click(button);
  expect(button).toHaveAttribute('aria-expanded', 'true');
  const dialog = screen.getByRole('dialog', { name: 'Regular, low quality' });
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
  expect(cell(/^Regular, low quality/)).toHaveFocus();
  expect(cell(/^Regular, low quality/)).toHaveTextContent('Up to 12 h');
});

test('below 1024 px of window the cell opens a sheet with Done', async () => {
  stubViewportWidth(768);
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(cell(/^Regular, high quality/));
  const sheet = screen.getByRole('dialog', { name: 'Regular, high quality' });
  expect(sheet).not.toHaveAttribute('data-popover');
  await user.click(within(sheet).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('offers Not kept apart on event cells only', async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(cell(/^Regular, high quality/));
  let dialog = screen.getByRole('dialog', { name: 'Regular, high quality' });
  expect(within(dialog).queryByRole('radio', { name: 'Not kept apart' })).not.toBeInTheDocument();
  expect(within(dialog).getByRole('radio', { name: 'Up to' })).toBeChecked();
  await user.keyboard('{Escape}');

  await user.click(cell(/^Events, low quality/));
  dialog = screen.getByRole('dialog', { name: 'Events, low quality' });
  expect(within(dialog).getByRole('radio', { name: 'Not kept apart' })).toBeChecked();
  expect(within(dialog).getByRole('radio', { name: 'As space allows' })).toBeInTheDocument();
});

test('under Fixed days a regular cell offers no As space allows', async () => {
  stubViewportWidth(1440);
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
  await user.click(cell(/^Regular, low quality/));
  const dialog = screen.getByRole('dialog', { name: 'Regular, low quality' });
  expect(within(dialog).queryByRole('radio', { name: 'As space allows' })).not.toBeInTheDocument();
  await user.keyboard('{Escape}');
  // With both event cells kept with the regular footage, they stay pressable: the only way back.
  await user.click(cell(/^Events, high quality/));
  expect(screen.getByRole('dialog', { name: 'Events, high quality' })).toBeInTheDocument();
});

test('picks a preset and shows Custom after an edit', async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={presetGrid('standard')} onChange={onChange} />);
  const presets = screen.getByRole('radiogroup', { name: 'Preset' });
  expect(within(presets).getByRole('radio', { name: 'Standard' })).toBeChecked();
  // Custom is what an edited grid shows, never a choice to press.
  expect(within(presets).getByRole('radio', { name: 'Custom' })).toBeDisabled();

  await user.click(within(presets).getByRole('radio', { name: 'Saver' }));
  expect(lastGrid(onChange).cells).toEqual(presetGrid('saver').cells);
  expect(within(presets).getByRole('radio', { name: 'Saver' })).toBeChecked();
  expect(cell(/^Regular, high quality/)).toHaveTextContent('Up to 12 h');

  await user.click(cell(/^Regular, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Regular, high quality' });
  await user.click(within(dialog).getByRole('radio', { name: 'As space allows' }));
  await user.keyboard('{Escape}');
  expect(within(presets).getByRole('radio', { name: 'Custom' })).toBeChecked();

  await user.click(within(presets).getByRole('radio', { name: 'Events only' }));
  expect(lastGrid(onChange).regularKept).toBe(false);
  expect(cell(/^Regular, high quality/)).toHaveTextContent('Not kept (events only)');
});

test('hides the presets when presets is false', () => {
  render(<Harness start={CUSTOM} presets={false} />);
  expect(screen.queryByRole('radiogroup', { name: 'Preset' })).not.toBeInTheDocument();
  expect(cell(/^Regular, high quality/)).toBeInTheDocument();
});

test('the Kept switch turns regular footage off and on', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Harness start={CUSTOM} onChange={onChange} />);
  // Its name starts with the word on screen (WCAG 2.5.3), then says what is kept.
  const kept = screen.getByRole('switch', { name: 'Kept, regular footage' });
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
    screen.getByText('Regular, high quality: Up to 0 h is not a cap; choose As space allows'),
  ).toBeVisible();
  // The cell is not pressed while regular footage is not kept, but it is still described by its problem.
  expect(cell(/^Regular, high quality/)).toHaveAccessibleDescription(
    'Regular, high quality: Up to 0 h is not a cap; choose As space allows',
  );
});

test('the problem in the editor describes its field', async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} />);
  await user.click(cell(/^Regular, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Regular, high quality' });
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
  const user = userEvent.setup();
  render(<Harness start={CUSTOM} marks={{ eventLow: { error: 'Bullseye refused this value' } }} />);
  // A problem the screen passes (Bullseye's refusal) is said under the cell, named by it.
  expect(cell(/^Events, low quality/)).toHaveAccessibleDescription(
    'Events, low quality: Bullseye refused this value',
  );
  expect(cell(/^Events, low quality/)).toHaveAttribute('data-invalid');
  expect(cell(/^Regular, high quality/)).not.toHaveAttribute('data-invalid');

  // The grid's own validation names the cell too, under the cell and in its popover.
  await user.click(cell(/^Regular, high quality/));
  const dialog = screen.getByRole('dialog', { name: 'Regular, high quality' });
  const field = within(dialog).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '0');
  expect(within(dialog).getByText('Up to 0 h is not a cap; choose As space allows')).toBeVisible();
  await user.keyboard('{Escape}');
  expect(cell(/^Regular, high quality/)).toHaveAccessibleDescription(
    'Regular, high quality: Up to 0 h is not a cap; choose As space allows',
  );
});

test('stacks into Regular and Events groups in a narrow container', () => {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-retention-grid') ? 360 : 0;
  });
  render(<Harness start={CUSTOM} />);
  const regular = screen.getByRole('group', { name: 'Regular' });
  const events = screen.getByRole('group', { name: 'Events' });
  expect(within(regular).getByRole('button', { name: /^Regular, high quality/ })).toHaveTextContent(
    'High quality',
  );
  expect(
    within(regular).getByRole('button', { name: /^Regular, low quality/ }),
  ).toBeInTheDocument();
  expect(
    within(regular).getByRole('switch', { name: 'Kept, regular footage' }),
  ).toBeInTheDocument();
  expect(within(events).getAllByRole('button')).toHaveLength(2);
  expect(document.querySelector('[data-retention-grid]')).toHaveAttribute('data-layout', 'stack');
});

test('keeps the 2×2 grid in a wide container', () => {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-retention-grid') ? 560 : 0;
  });
  render(<Harness start={CUSTOM} />);
  expect(document.querySelector('[data-retention-grid]')).toHaveAttribute('data-layout', 'grid');
  expect(screen.queryByRole('group', { name: 'Events' })).not.toBeInTheDocument();
  expect(screen.getByRole('group', { name: 'Kept footage' })).toBeInTheDocument();
});

test('has no "·" and no "the box" in its text', async () => {
  stubViewportWidth(1440);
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
