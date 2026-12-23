import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { stubNoRoomInline, stubViewportWidth } from '../test/viewport';
import { RetentionGrid } from '../screens/settings/RetentionGridView';
import { type GridState } from '../screens/settings/retentionGrid';
import { cellNumbers, keptEstimates } from '../screens/settings/retentionNumbers';
import { SegmentedControl } from './SegmentedControl';
import { CompactRows, SettingRow } from './SettingRow';

/*
 * A short choice is drawn in its row on a computer and opens a popover on a phone. On a wide window a choice that fits its row (the owner's case: three rules) is drawn in the row,
 * no popover; on a phone or a narrow window, or where it does not fit, the row opens it as before.
 * And the row's inset is the same on the right as on the left ("There is padding on the left but
 * none on the right").
 */

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const GRID: GridState = {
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

function Grid({
  onChange,
  start = GRID,
}: {
  onChange?: (next: GridState) => void;
  start?: GridState;
}) {
  const [grid, setGrid] = useState(start);
  return (
    <RetentionGrid
      presets
      grid={grid}
      estimates={estimatesOf(grid)}
      onChange={(next) => {
        onChange?.(next);
        setGrid(next);
      }}
    />
  );
}

const openers = () =>
  [...document.querySelectorAll('[data-retention-grid] [aria-haspopup="dialog"]')] as HTMLElement[];

test('on a wide window each row draws its rules in the row, never a popover to open', async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  const onChange = vi.fn<(next: GridState) => void>();
  render(<Grid onChange={onChange} />);
  expect(openers()).toHaveLength(0);
  const events = screen.getByRole('radiogroup', { name: 'Events, low quality' });
  expect(within(events).getAllByRole('radio')).toHaveLength(3);
  expect(within(events).getByRole('radio', { name: 'Same as continuous' })).toBeChecked();

  const low = screen.getByRole('radiogroup', { name: 'Continuous, low quality' });
  expect(within(low).getByRole('radio', { name: 'Max allocated' })).toBeChecked();
  // Its number stays beside the choice.
  const row = low.closest('[data-cell]') as HTMLElement;
  expect(row).toHaveTextContent('2 d, 14 d expected');
  await user.click(within(low).getByRole('radio', { name: 'Up to' }));
  expect(onChange.mock.lastCall?.[0].cells.regularLow).toEqual({ kind: 'upTo', hours: 24 });
  // Up to shows its amount in place, named by its row.
  expect(
    within(row).getByRole('spinbutton', { name: 'Continuous, low quality, up to' }),
  ).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).toBeNull();
});

test("on a wide window every row holds the numbers' column, so the controls end at one edge", async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  render(<Grid />);
  // An Up to row at its own cap shows no number, but keeps the column empty.
  await user.click(
    within(screen.getByRole('radiogroup', { name: 'Continuous, low quality' })).getByRole('radio', {
      name: 'Up to',
    }),
  );
  const columns = [...document.querySelectorAll('[data-cell] [data-detail]')];
  expect(columns).toHaveLength(4);
  expect(
    readFileSync(join(__dirname, '../screens/settings/RetentionGridView.module.css'), 'utf8'),
  ).toMatch(/\.inlineControl \.detail\s*\{[^}]*min-width:\s*var\(--retention-detail-width/);
});

test("on a wide window a row's rules are described by its number, as the pressed row's name says it", () => {
  stubViewportWidth(1440);
  render(<Grid />);
  expect(
    screen.getByRole('radiogroup', { name: 'Continuous, low quality' }),
  ).toHaveAccessibleDescription('2 d, 14 d expected');
  expect(
    screen.getByRole('radiogroup', { name: 'Events, low quality' }),
  ).not.toHaveAccessibleDescription();
});

test('on a wide window under Fixed days a regular row is its amount alone, no rules to pick', () => {
  stubViewportWidth(1440);
  render(
    <Grid
      start={{
        strategy: 'days',
        regularKept: true,
        cells: {
          regularHigh: { kind: 'upTo', hours: 240 },
          regularLow: { kind: 'upTo', hours: 720 },
          eventHigh: { kind: 'space' },
          eventLow: { kind: 'space' },
        },
      }}
    />,
  );
  expect(screen.queryByRole('radiogroup', { name: 'Continuous, high quality' })).toBeNull();
  expect(
    screen.getByRole('spinbutton', { name: 'Continuous, high quality, up to' }),
  ).toBeInTheDocument();
  expect(screen.getByRole('radiogroup', { name: 'Events, high quality' })).toBeInTheDocument();
  expect(openers()).toHaveLength(0);
});

test('on a wide window with Kept off the regular rows say so as text, with nothing to pick', async () => {
  stubViewportWidth(1440);
  const user = userEvent.setup();
  render(<Grid />);
  await user.click(screen.getByRole('switch', { name: 'Kept, continuous footage' }));
  expect(screen.getAllByText('Not kept (events only)')).toHaveLength(2);
  expect(screen.queryByRole('radiogroup', { name: 'Continuous, high quality' })).toBeNull();
  expect(screen.queryByRole('radiogroup', { name: 'Continuous, low quality' })).toBeNull();
  expect(screen.getByRole('radiogroup', { name: 'Events, low quality' })).toBeInTheDocument();
});

test("the numbers' column is sized by every number as drawn, not by the longest in letters", () => {
  stubViewportWidth(1440);
  render(<Grid />);
  // The probe holds each number, laid one over another, so its slot is as wide as the widest drawn.
  const slot = document.querySelector('[data-fit-probe] [data-probe-detail]') as HTMLElement;
  const drawn = [...slot.children].map((one) => one.textContent);
  expect(drawn).toEqual(expect.arrayContaining(['6 h of up to 12 h', '2 d, 14 d expected']));
});

test('a popover open when the row turns inline closes, and the focus goes to the row', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  const { rerender } = render(<Grid />);
  await user.click(screen.getByRole('button', { name: /^Events, low quality/ }));
  expect(screen.getByRole('dialog', { name: 'Events, low quality' })).toBeInTheDocument();
  // The window widens: the rows fit again.
  vi.restoreAllMocks();
  rerender(<Grid />);
  expect(screen.queryByRole('dialog')).toBeNull();
  const rules = screen.getByRole('radiogroup', { name: 'Events, low quality' });
  expect(within(rules).getByRole('radio', { name: 'Same as continuous' })).toHaveFocus();
});

test('on a wide window a row whose choice does not fit opens it in a popover, as before', async () => {
  stubViewportWidth(1440);
  stubNoRoomInline();
  const user = userEvent.setup();
  render(<Grid />);
  expect(openers()).toHaveLength(4);
  expect(screen.queryByRole('radiogroup', { name: 'Events, low quality' })).toBeNull();
  await user.click(screen.getByRole('button', { name: /^Events, low quality/ }));
  expect(screen.getByRole('dialog', { name: 'Events, low quality' })).toHaveAttribute(
    'data-popover',
  );
});

test.each([390, 768])(
  'at %i px a row opens its choice in a bottom sheet, as before',
  async (width) => {
    stubViewportWidth(width);
    const user = userEvent.setup();
    render(<Grid />);
    expect(openers()).toHaveLength(4);
    await user.click(screen.getByRole('button', { name: /^Events, low quality/ }));
    const sheet = screen.getByRole('dialog', { name: 'Events, low quality' });
    expect(sheet).not.toHaveAttribute('data-popover');
    expect(within(sheet).getAllByRole('radio')).toHaveLength(3);
  },
);

test("a row's inset is the same on the right as on the left, pressed or inline", () => {
  stubViewportWidth(390);
  const { unmount } = render(<Grid />);
  const button = screen.getByRole('button', { name: /^Continuous, low quality/ });
  const pressed = getComputedStyle(button);
  expect(pressed.paddingLeft).not.toBe('0px');
  expect(pressed.paddingRight).toBe(pressed.paddingLeft);
  unmount();

  stubViewportWidth(1440);
  render(<Grid />);
  const line = screen
    .getByRole('radiogroup', { name: 'Continuous, low quality' })
    .closest('[data-cell-line]') as HTMLElement;
  const inline = getComputedStyle(line);
  expect(inline.paddingLeft).not.toBe('0px');
  expect(inline.paddingRight).toBe(inline.paddingLeft);
});

test("a setting row's choice of three that fits sits in the row on a wide window, no button to open it", () => {
  stubViewportWidth(1440);
  render(
    <CompactRows value>
      <SettingRow label="Recording" labelFor="group" kind="choice" summary="Always">
        {() => (
          <SegmentedControl
            label="Recording"
            options={[
              { value: 'always', label: 'Always' },
              { value: 'events', label: 'On events' },
              { value: 'off', label: 'Off' },
            ]}
            value="always"
            onChange={() => undefined}
          />
        )}
      </SettingRow>
    </CompactRows>,
  );
  expect(screen.getByRole('radiogroup', { name: 'Recording' })).toBeInTheDocument();
  expect(document.querySelector('[data-setting-summary]')).toBeNull();
});

test("a setting row's choice keeps the same inset on both sides of its band", () => {
  // The band behind a choice row reaches the same 8 px past the row on the left and the right,
  // so the label and the value sit the same distance in from its edges.
  const rules = readFileSync(join(__dirname, 'SettingRow.module.css'), 'utf8');
  expect(rules).toMatch(
    /\[data-placement='sheet'\] \.summary::before\s*\{[^}]*inset:\s*0 calc\(-1 \* var\(--space-2\)\);/,
  );
});
