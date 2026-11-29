import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Video } from 'lucide-react';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { stubViewportWidth } from '../test/viewport';
import { PanelRow } from '../filters/SettingRows';
import { RetentionGrid } from '../screens/settings/RetentionGridView';
import { type GridState } from '../screens/settings/retentionGrid';
import { cellNumbers, keptEstimates } from '../screens/settings/retentionNumbers';
import { SegmentedControl } from './SegmentedControl';
import { CompactRows, SettingRow } from './SettingRow';
import { SettingsMenu } from './SettingsLayout';

/*
 * A choice row changes its value in place (a popover on a wide window, a bottom
 * sheet on a phone), so it draws no "›": a chevron says "this goes to another page". Only a row that
 * really goes somewhere (a settings menu entry) keeps it.
 */

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const CHEVRON = '.lucide-chevron-right';
const MODES = [
  { value: 'always', label: 'Always' },
  { value: 'events', label: 'On events' },
  { value: 'off', label: 'Off' },
] as const;

function ChoiceRow({ onReset = () => undefined }: { onReset?: () => void }) {
  const [mode, setMode] = useState('always');
  return (
    <CompactRows value>
      <SettingRow
        label="Recording"
        labelFor="group"
        kind="choice"
        info="When the camera records."
        reset={{ text: 'Reset', name: 'Reset Recording', onReset }}
        note="Footage is kept by the Retention page."
        noteAction={<a href="#/settings/storage/retention">Retention</a>}
        summary={MODES.find((one) => one.value === mode)?.label ?? ''}
      >
        {(ids) => (
          <SegmentedControl
            label="Recording"
            options={MODES}
            value={mode}
            describedBy={ids.describedBy}
            onChange={setMode}
          />
        )}
      </SettingRow>
    </CompactRows>
  );
}

const choiceRow = () =>
  document.querySelector('[data-setting-row="label:Recording"]') as HTMLElement;

test('a choice row draws no chevron, and its name says it opens a choice', () => {
  stubViewportWidth(390);
  render(<ChoiceRow />);
  const summary = screen.getByRole('button', { name: 'Recording Always Change' });
  expect(summary).toHaveAttribute('aria-haspopup', 'dialog');
  expect(choiceRow().querySelector(CHEVRON)).toBeNull();
  expect(summary.querySelector('svg')).toBeNull();
});

test('the (i), the reset and a link in the note are pressed as themselves, and do not open the choice', async () => {
  stubViewportWidth(390);
  // The real pointer check: each of these takes the pointer itself.
  const user = userEvent.setup();
  const onReset = vi.fn();
  render(<ChoiceRow onReset={onReset} />);

  await user.click(screen.getByRole('button', { name: 'More about Recording' }));
  await user.click(screen.getByRole('button', { name: 'Reset Recording' }));
  expect(onReset).toHaveBeenCalledTimes(1);
  await user.click(screen.getByRole('link', { name: 'Retention' }));
  expect(screen.queryByRole('dialog', { name: 'Recording' })).toBeNull();

  await user.click(screen.getByRole('button', { name: 'Recording Always Change' }));
  expect(screen.getByRole('dialog', { name: 'Recording' })).toBeInTheDocument();
});

test("a press on the label's words opens the choice", async () => {
  stubViewportWidth(390);
  // The words let the pointer through to the row's button (`pointer-events: none`), which jsdom
  // cannot hit-test past; they are its `<label for>` too, which is what is pressed here.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  render(<ChoiceRow />);
  await user.click(within(choiceRow()).getByText('Recording'));
  const sheet = screen.getByRole('dialog', { name: 'Recording' });
  expect(within(sheet).getByRole('radio', { name: 'Always' })).toBeChecked();
});

test("what covers the row's button lets the pointer through to it, except what is pressable itself", () => {
  stubViewportWidth(390);
  render(<ChoiceRow />);
  const row = choiceRow();
  const pointer = (element: Element | null | undefined) =>
    getComputedStyle(element as Element).pointerEvents;
  // The label, the value's line and the note (and an error) lie over the row's ::before.
  expect(pointer(row.querySelector('[id$="-label"]')?.parentElement)).toBe('none');
  expect(pointer(row.querySelector('[data-setting-summary]')?.parentElement)).toBe('none');
  expect(pointer(screen.getByText('Footage is kept by the Retention page.'))).toBe('none');
  // The button itself, the (i), the reset and the note's link take it.
  expect(pointer(screen.getByRole('button', { name: 'Recording Always Change' }))).not.toBe('none');
  expect(pointer(screen.getByRole('button', { name: 'More about Recording' }))).not.toBe('none');
  expect(pointer(screen.getByRole('link', { name: 'Retention' }))).not.toBe('none');
  expect(css('SettingRow.module.css')).toMatch(
    /\[data-placement='sheet'\][^{]*\.error[^{]*\{[^}]*pointer-events:\s*none/,
  );
});

const css = (path: string) => readFileSync(join(__dirname, path), 'utf8');

test('the row has a hover, a pressed state and a focus ring of its own, over the whole row', () => {
  const rules = css('SettingRow.module.css');
  expect(rules).toMatch(/\.summary::before\s*\{[^}]*inset:\s*0/);
  expect(rules).toMatch(/\.summary:hover::before\s*\{[^}]*--color-surface-raised-hover/);
  expect(rules).toMatch(/\.summary:active::before\s*\{[^}]*background/);
  expect(rules).toMatch(/\.summary:focus-visible::before\s*\{[^}]*--color-focus-ring/);
});

const tokens = readFileSync(join(__dirname, '../../../design-system/tokens.css'), 'utf8');

test('a row on a card lights with the raised hover, a token in the light and both dark themes', () => {
  expect(tokens.match(/--color-surface-raised-hover:\s*#[0-9a-f]{6}/g)).toHaveLength(3);
  expect(css('../filters/filters.module.css')).toMatch(
    /button\.filtersSettingRow:hover\s*\{[^}]*--color-surface-raised-hover/,
  );
  expect(css('../screens/settings/RetentionGridView.module.css')).toMatch(
    /\.rowButton:hover[^{]*\{[^}]*--color-surface-raised-hover/,
  );
});

test("a choice row's value is in the accent colour, so it reads as something to change", () => {
  expect(css('SettingRow.module.css')).toMatch(/\.summaryValue\s*\{[^}]*--color-text-accent/);
  expect(css('../filters/filters.module.css')).toMatch(
    /button\.filtersSettingRow \.filtersSettingValue\s*\{[^}]*--color-text-accent/,
  );
  expect(css('../screens/settings/RetentionGridView.module.css')).toMatch(
    /\.rowButton \.rule\s*\{[^}]*--color-text-accent/,
  );
});

test("the retention grid's stacked rows, which open their rule in place, draw no chevron", () => {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-retention-grid') ? 360 : 0;
  });
  const grid: GridState = {
    strategy: 'space',
    regularKept: true,
    cells: {
      regularHigh: { kind: 'upTo', hours: 12 },
      regularLow: { kind: 'space' },
      eventHigh: { kind: 'upTo', hours: 168 },
      eventLow: { kind: 'apart' },
    },
  };
  render(
    <RetentionGrid
      presets={false}
      grid={grid}
      estimates={keptEstimates(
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
      )}
      onChange={() => undefined}
    />,
  );
  expect(document.querySelector('[data-retention-grid]')).toHaveAttribute('data-layout', 'rows');
  expect(document.querySelector(`[data-retention-grid] ${CHEVRON}`)).toBeNull();
});

test("a notification panel's row opens its editor under it: a caret that turns, never a chevron", () => {
  const { rerender } = render(
    <PanelRow label="Urgency" value="Normal" expanded={false} onOpen={() => undefined} />,
  );
  const row = screen.getByRole('button', { name: 'Urgency: Normal' });
  expect(row.querySelector(CHEVRON)).toBeNull();
  const caret = row.querySelector('.lucide-chevron-down');
  expect(caret).not.toBeNull();
  expect(getComputedStyle(caret as Element).transform).not.toContain('rotate');
  rerender(<PanelRow label="Urgency" value="Normal" expanded onOpen={() => undefined} />);
  expect(getComputedStyle(row.querySelector('.lucide-chevron-down') as Element).transform).toBe(
    'rotate(180deg)',
  );
});

test('a settings menu entry, which goes to its page, keeps its chevron', () => {
  render(
    <SettingsMenu
      label="Settings"
      activeId={null}
      groups={[
        [{ id: 'recording', label: 'Recording', icon: Video, href: '#/settings/recording' }],
      ]}
    />,
  );
  const entry = screen.getByRole('link', { name: 'Recording' });
  expect(entry).toHaveAttribute('href', '#/settings/recording');
  expect(entry.querySelector(CHEVRON)).not.toBeNull();
});
