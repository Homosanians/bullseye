import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { stubViewportWidth } from '../test/viewport';
import { SegmentedControl } from './SegmentedControl';
import { CompactRows, SettingRow } from './SettingRow';
import { Slider } from './Slider';
import { Switch } from './Switch';
import { focusRow } from '../screens/settings/SectionForm';

afterEach(() => {
  vi.unstubAllGlobals();
});

const PHONE = 390;
const DESKTOP = 1440;

const MODES = [
  { value: 'always', label: 'Always' },
  { value: 'events', label: 'On events' },
  { value: 'off', label: 'Off' },
] as const;

/** A row of every kind, as a camera's settings panel draws them. */
function Rows({ onMode = () => undefined }: { onMode?: (next: string) => void }) {
  const [mode, setMode] = useState('always');
  const [level, setLevel] = useState(40);
  return (
    <CompactRows value>
      <SettingRow label="Record audio" labelFor="group">
        {(ids) => (
          <Switch
            label="Record audio"
            hideLabel
            checked
            describedBy={ids.describedBy}
            onChange={() => undefined}
          />
        )}
      </SettingRow>
      <SettingRow
        label="Recording"
        labelFor="group"
        kind="choice"
        summary={MODES.find((one) => one.value === mode)?.label ?? ''}
      >
        {(ids) => (
          <SegmentedControl
            label="Recording"
            options={MODES}
            value={mode}
            describedBy={ids.describedBy}
            onChange={(next) => {
              setMode(next);
              onMode(next);
            }}
          />
        )}
      </SettingRow>
      <SettingRow label="Sensitivity" kind="slider" summary={`${String(level)}%`}>
        {(ids) => (
          <Slider
            id={ids.controlId}
            label="Sensitivity"
            layout="inline"
            value={level}
            onChange={setLevel}
          />
        )}
      </SettingRow>
      <SettingRow label="Zones" labelFor="group" kind="block">
        {() => <table aria-label="Zones list" />}
      </SettingRow>
    </CompactRows>
  );
}

const row = (label: string) => document.querySelector(`[data-setting-row="label:${label}"]`);

test('at a desktop width every control sits in the right column, and a table is a block of its own', () => {
  stubViewportWidth(DESKTOP);
  render(<Rows />);
  expect(row('Record audio')).toHaveAttribute('data-placement', 'right');
  expect(row('Recording')).toHaveAttribute('data-placement', 'right');
  expect(row('Sensitivity')).toHaveAttribute('data-placement', 'right');
  expect(row('Zones')).toHaveAttribute('data-placement', 'block');
  // The choice is drawn in the row itself: no summary button.
  expect(screen.getByRole('radiogroup', { name: 'Recording' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Recording/ })).toBeNull();
});

test('on a phone a switch stays right, a choice becomes a summary row, a slider goes under its label', () => {
  stubViewportWidth(PHONE);
  render(<Rows />);
  expect(row('Record audio')).toHaveAttribute('data-placement', 'right');
  expect(row('Recording')).toHaveAttribute('data-placement', 'sheet');
  expect(row('Sensitivity')).toHaveAttribute('data-placement', 'below');
  expect(row('Zones')).toHaveAttribute('data-placement', 'block');

  // "Recording … Always": the row is a button named by the label, the value and Change.
  const summary = screen.getByRole('button', { name: 'Recording Always Change' });
  expect(summary).toHaveAttribute('aria-haspopup', 'dialog');
  expect(summary).toHaveAttribute('aria-expanded', 'false');
  expect(screen.queryByRole('radiogroup', { name: 'Recording' })).toBeNull();

  // The slider's value is on the label's line.
  expect(within(row('Sensitivity') as HTMLElement).getByText('40%')).toBeInTheDocument();
});

test('one rule per kind: the same kind is placed the same way whatever its label or value', () => {
  stubViewportWidth(PHONE);
  render(
    <CompactRows value>
      <SettingRow label="A" labelFor="group" kind="choice" summary="Short">
        {() => <span />}
      </SettingRow>
      <SettingRow
        label="A much longer label that would have wrapped in the old row"
        labelFor="group"
        kind="choice"
        summary="A long value as well"
      >
        {() => <span />}
      </SettingRow>
    </CompactRows>,
  );
  const rows = document.querySelectorAll('[data-setting-row]');
  expect(Array.from(rows, (one) => one.getAttribute('data-placement'))).toEqual(['sheet', 'sheet']);
});

test('the summary opens a sheet with the full control; a pick is kept as the row kept it, and Done closes it', async () => {
  stubViewportWidth(PHONE);
  const user = userEvent.setup();
  const onMode = vi.fn();
  render(<Rows onMode={onMode} />);

  await user.click(screen.getByRole('button', { name: 'Recording Always Change' }));
  const sheet = screen.getByRole('dialog', { name: 'Recording' });
  await user.click(within(sheet).getByRole('radio', { name: 'Off' }));
  expect(onMode).toHaveBeenCalledWith('off');

  await user.click(within(sheet).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).toBeNull();
  // The row shows what was picked, and the focus is back on it.
  const summary = screen.getByRole('button', { name: 'Recording Off Change' });
  expect(summary).toHaveFocus();
});

test('the sheet is reached and left by keyboard: Enter opens it, the focus moves in, Escape closes it', async () => {
  stubViewportWidth(PHONE);
  const user = userEvent.setup();
  render(<Rows />);

  const summary = screen.getByRole('button', { name: 'Recording Always Change' });
  summary.focus();
  await user.keyboard('{Enter}');
  const sheet = screen.getByRole('dialog', { name: 'Recording' });
  expect(summary).toHaveAttribute('aria-expanded', 'true');
  expect(sheet).toContainElement(document.activeElement as HTMLElement);

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(summary).toHaveFocus();

  // Space opens it too.
  await user.keyboard(' ');
  expect(screen.getByRole('dialog', { name: 'Recording' })).toBeInTheDocument();
});

test('a refused choice on a phone marks its summary, its error read out with it', () => {
  stubViewportWidth(PHONE);
  render(
    <CompactRows value>
      <SettingRow
        label="Recording"
        labelFor="group"
        kind="choice"
        summary="Always"
        error="Not allowed here."
      >
        {() => <span />}
      </SettingRow>
    </CompactRows>,
  );
  const summary = screen.getByRole('button', { name: 'Recording Always Change' });
  expect(summary).toHaveAttribute('data-invalid');
  expect(summary).toHaveAccessibleDescription('Not allowed here.');
});

test('a link or a reset that asks for a sheet row focuses its summary, the control being in the sheet', () => {
  stubViewportWidth(PHONE);
  render(
    <CompactRows value>
      <SettingRow
        label="Recording"
        labelFor="group"
        kind="choice"
        summary="Always"
        reset={{ text: 'Reset to default: Always', onReset: () => undefined }}
      >
        {() => <span />}
      </SettingRow>
    </CompactRows>,
  );
  focusRow(row('Recording') as HTMLElement);
  expect(screen.getByRole('button', { name: 'Recording Always Change' })).toHaveFocus();
});

test('a control that saves at once closes its sheet on success, and only in a sheet is it asked to', async () => {
  stubViewportWidth(PHONE);
  const user = userEvent.setup();
  const closers: (string | undefined)[] = [];
  render(
    <CompactRows value>
      <SettingRow label="Follow" labelFor="group" kind="choice" summary="Off">
        {(ids) => (
          <button
            type="button"
            onClick={() => {
              closers.push(typeof ids.closeSheet);
              ids.closeSheet?.();
            }}
          >
            Pick
          </button>
        )}
      </SettingRow>
    </CompactRows>,
  );
  await user.click(screen.getByRole('button', { name: 'Follow Off Change' }));
  await user.click(within(screen.getByRole('dialog', { name: 'Follow' })).getByText('Pick'));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(closers).toEqual(['function']);
});

/** Gives the elements of a test their box widths (jsdom lays nothing out): `data-test-width`, `data-test-room`. */
function stubWidths(rowWidth = 700) {
  const width = (element: HTMLElement) => Number(element.dataset.testWidth ?? 0);
  const room = (element: HTMLElement) =>
    Number(element.dataset.testRoom ?? element.dataset.testWidth ?? 0);
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return width(this);
  });
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.hasAttribute('data-setting-row') ? rowWidth : room(this);
  });
}

test('between 600 and 1023 px a choice that fits stays in the right column, one that does not opens a sheet', () => {
  stubViewportWidth(768);
  stubWidths();
  render(
    <CompactRows value>
      <SettingRow label="Fits" labelFor="group" kind="choice" summary="Short">
        {() => <div data-test-width="200" />}
      </SettingRow>
      <SettingRow label="Too wide" labelFor="group" kind="choice" summary="Long">
        {() => <div data-test-width="520" data-test-room="240" />}
      </SettingRow>
    </CompactRows>,
  );
  expect(row('Fits')).toHaveAttribute('data-placement', 'right');
  expect(row('Too wide')).toHaveAttribute('data-placement', 'sheet');
  expect(screen.getByRole('button', { name: 'Too wide Long Change' })).toHaveAttribute(
    'aria-haspopup',
    'dialog',
  );
  vi.restoreAllMocks();
});

test('a refused save of a sheet row marks its value, with the reason in its description', () => {
  stubViewportWidth(PHONE);
  render(
    <CompactRows value>
      <SettingRow
        label="Pause until"
        labelFor="group"
        kind="choice"
        summary="Not paused"
        saveFailure={{ reason: 'Bullseye could not be reached.', onEnd: () => undefined }}
      >
        {() => <span />}
      </SettingRow>
    </CompactRows>,
  );
  const summary = screen.getByRole('button', { name: 'Pause until Not paused Change' });
  expect(summary).toHaveAttribute('data-invalid');
  expect(summary).toHaveAccessibleDescription(/Bullseye could not be reached\./);
});

test('a row narrower than 420 px follows the phone rules, whatever the window: a choice is a sheet row, a slider goes under', () => {
  stubViewportWidth(DESKTOP);
  stubWidths(380);
  render(<Rows />);
  expect(row('Record audio')).toHaveAttribute('data-placement', 'right');
  expect(row('Recording')).toHaveAttribute('data-placement', 'sheet');
  expect(row('Sensitivity')).toHaveAttribute('data-placement', 'below');
  vi.restoreAllMocks();
});

test('a row 420 px or wider keeps the right column, even in a phone-wide window', () => {
  stubViewportWidth(PHONE);
  stubWidths(480);
  render(<Rows />);
  expect(row('Recording')).toHaveAttribute('data-placement', 'right');
  expect(row('Sensitivity')).toHaveAttribute('data-placement', 'right');
  vi.restoreAllMocks();
});

test('a narrow row on a desktop window opens its choice in a popover by the row, never a bottom sheet', async () => {
  stubViewportWidth(DESKTOP);
  stubWidths(380);
  const user = userEvent.setup();
  const onMode = vi.fn();
  render(<Rows onMode={onMode} />);
  const summary = screen.getByRole('button', { name: 'Recording Always Change' });
  await user.click(summary);
  const popup = screen.getByRole('dialog', { name: 'Recording' });
  expect(popup.closest('[data-popover]')).not.toBeNull();
  expect(screen.queryByTestId('sheet-scrim')).toBeNull();
  expect(summary).toHaveAttribute('aria-expanded', 'true');
  await user.click(within(popup).getByRole('radio', { name: 'Off' }));
  expect(onMode).toHaveBeenCalledWith('off');
  // Escape closes it and gives the focus back to the row's value.
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(screen.getByRole('button', { name: 'Recording Off Change' })).toHaveFocus();
  vi.restoreAllMocks();
});

test('a narrow row below 1024 px still opens its choice in the bottom sheet', async () => {
  stubViewportWidth(900);
  stubWidths(380);
  const user = userEvent.setup();
  render(<Rows />);
  await user.click(screen.getByRole('button', { name: 'Recording Always Change' }));
  expect(screen.getByTestId('sheet-scrim')).toBeInTheDocument();
  expect(screen.getByRole('dialog', { name: 'Recording' }).closest('[data-popover]')).toBeNull();
  vi.restoreAllMocks();
});

test('a save that succeeds at once in the desktop popover closes it and gives the focus back to the row', async () => {
  stubViewportWidth(DESKTOP);
  stubWidths(380);
  const user = userEvent.setup();
  render(
    <CompactRows value>
      <SettingRow label="Follow" labelFor="group" kind="choice" summary="Off">
        {(ids) => (
          <button type="button" onClick={() => ids.closeSheet?.()}>
            Pick
          </button>
        )}
      </SettingRow>
    </CompactRows>,
  );
  const summary = screen.getByRole('button', { name: 'Follow Off Change' });
  await user.click(summary);
  const popup = screen.getByRole('dialog', { name: 'Follow' });
  expect(popup.closest('[data-popover]')).not.toBeNull();
  await user.click(within(popup).getByText('Pick'));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(summary).toHaveFocus();
  vi.restoreAllMocks();
});
