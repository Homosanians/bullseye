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
import { cellEstimates, type GridState } from '../screens/settings/retentionGrid';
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

test('the whole row is the button: a press on the label opens the choice, the (i) and reset do not', async () => {
  stubViewportWidth(390);
  // The label's words let the pointer through to the row's button (`pointer-events: none`, which
  // jsdom cannot hit-test past); they are its `<label for>` too, which is what is pressed here.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  const onReset = vi.fn();
  render(<ChoiceRow onReset={onReset} />);

  await user.click(screen.getByRole('button', { name: 'More about Recording' }));
  await user.click(screen.getByRole('button', { name: 'Reset Recording' }));
  expect(onReset).toHaveBeenCalledTimes(1);
  expect(screen.queryByRole('dialog', { name: 'Recording' })).toBeNull();

  await user.click(within(choiceRow()).getByText('Recording'));
  const sheet = screen.getByRole('dialog', { name: 'Recording' });
  expect(within(sheet).getByRole('radio', { name: 'Always' })).toBeChecked();
});

const css = (path: string) => readFileSync(join(__dirname, path), 'utf8');

test('the row has a hover, a pressed state and a focus ring of its own, over the whole row', () => {
  const rules = css('SettingRow.module.css');
  expect(rules).toMatch(/\.summary::before\s*\{[^}]*inset:\s*0/);
  expect(rules).toMatch(/\.summary:hover::before\s*\{[^}]*--color-surface-hover/);
  expect(rules).toMatch(/\.summary:active::before\s*\{[^}]*background/);
  expect(rules).toMatch(/\.summary:focus-visible::before\s*\{[^}]*--color-focus-ring/);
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
      estimates={cellEstimates(grid, { high: 4, low: 14 }, { high: 7, low: null }, null)}
      onChange={() => undefined}
    />,
  );
  expect(document.querySelector('[data-retention-grid]')).toHaveAttribute('data-layout', 'stack');
  expect(document.querySelector(`[data-retention-grid] ${CHEVRON}`)).toBeNull();
});

test("a notification panel's row, which opens its editor in place under it, draws no chevron", () => {
  render(<PanelRow label="Urgency" value="Normal" expanded={false} onOpen={() => undefined} />);
  const row = screen.getByRole('button', { name: 'Urgency: Normal' });
  expect(row.querySelector(CHEVRON)).toBeNull();
  expect(row.querySelector('[data-chevron]')).toBeNull();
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
