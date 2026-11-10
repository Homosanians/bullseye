import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { stubViewportWidth } from '../../test/viewport';
import { chooseOption } from '../../test/chooseOption';
import type { EventRange } from './searchAddress';
import { TimeMenu } from './TimeMenu';

const ZONE = 'Europe/Berlin';
const NOW = Date.parse('2026-11-10T12:00:00Z');

function renderMenu(initial: EventRange = '24h') {
  const onChange = vi.fn();
  function Harness() {
    const [range, setRange] = useState<EventRange>(initial);
    return (
      <TimeMenu
        zone={ZONE}
        now={NOW}
        range={range}
        onChange={(next) => {
          onChange(next);
          setRange(next);
        }}
      />
    );
  }
  render(<Harness />);
  return { onChange, user: userEvent.setup() };
}

const field = () => screen.getByRole('button', { name: /^Time:/ });
const menu = () => screen.getByRole('dialog', { name: 'Time' });

async function pickDay(user: ReturnType<typeof userEvent.setup>, name: RegExp) {
  await user.click(within(menu()).getByRole('button', { name }));
}

test('the field says the range, and opens the menu with the days first and the presets kept', async () => {
  const { user } = renderMenu();
  expect(field()).toHaveTextContent('Last 24 hours');
  await user.click(field());
  expect(field()).toHaveAttribute('aria-expanded', 'true');
  const days = within(menu()).getByRole('radiogroup', { name: 'The day to pick' });
  expect(within(days).getByRole('radio', { name: /^From / })).toBeChecked();
  expect(within(menu()).getByRole('grid')).toBeInTheDocument();
  const quick = within(menu()).getByRole('combobox', { name: 'Quick ranges' });
  expect(quick).toHaveTextContent('Last 24 hours');
  await user.click(quick);
  expect(
    within(menu())
      .getAllByRole('option')
      .map((option) => option.textContent),
  ).toEqual([
    'Any time',
    'Last hour',
    'Last 24 hours',
    'Today',
    'Yesterday',
    'Last 7 days',
    'Last 30 days',
  ]);
});

test('two days picked show those whole days; the field reads them back as days', async () => {
  const { onChange, user } = renderMenu();
  await user.click(field());
  await pickDay(user, /November 5/);
  // The from day picked, the to day is next.
  expect(within(menu()).getByRole('radio', { name: /^To / })).toBeChecked();
  await pickDay(user, /November 10/);
  await user.click(within(menu()).getByRole('button', { name: 'Show these days' }));
  expect(onChange).toHaveBeenLastCalledWith({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-10T23:00:00Z'),
  });
  // Applied: the menu closes, and the field says the days.
  expect(screen.queryByRole('dialog', { name: 'Time' })).toBeNull();
  expect(field()).toHaveTextContent(/^5 to 10 Nov$|^Nov 5 to 10$/);
});

test('times are optional, and a time the clocks skip keeps the button off with the reason on the field', async () => {
  const { onChange, user } = renderMenu({
    from: Date.parse('2026-03-28T23:00:00Z'),
    to: Date.parse('2026-03-29T22:00:00Z'),
  });
  await user.click(field());
  const show = within(menu()).getByRole('button', { name: 'Show these days' });
  expect(show).toBeEnabled();
  fireEvent.change(within(menu()).getByLabelText('Start time (optional)'), {
    target: { value: '02:30' },
  });
  expect(show).toBeDisabled();
  expect(within(menu()).getByText(/skip this time/)).toBeInTheDocument();
  fireEvent.change(within(menu()).getByLabelText('Start time (optional)'), {
    target: { value: '04:00' },
  });
  await user.click(show);
  expect(onChange).toHaveBeenLastCalledWith({
    from: Date.parse('2026-03-29T02:00:00Z'),
    to: Date.parse('2026-03-29T22:00:00Z'),
  });
});

test('a preset applies at once and closes the menu', async () => {
  const { onChange, user } = renderMenu();
  await user.click(field());
  await chooseOption('Quick ranges', 'Last 7 days', user);
  expect(onChange).toHaveBeenLastCalledWith('7d');
  expect(screen.queryByRole('dialog', { name: 'Time' })).toBeNull();
  expect(field()).toHaveTextContent('Last 7 days');
});

test('with days chosen, the quick ranges say the days above', async () => {
  const { user } = renderMenu({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-10T23:00:00Z'),
  });
  await user.click(field());
  expect(within(menu()).getByRole('combobox', { name: 'Quick ranges' })).toHaveTextContent(
    'The days above',
  );
});

test('Escape closes the menu and gives the focus back to the field', async () => {
  const { user } = renderMenu();
  await user.click(field());
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog', { name: 'Time' })).toBeNull();
  expect(field()).toHaveFocus();
});

afterEach(() => {
  vi.unstubAllGlobals();
});

test('the keyboard stays in the calendar: open on the first day, pick it, go on to the last day', async () => {
  const { user } = renderMenu({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-06T23:00:00Z'),
  });
  await user.click(field());
  const first = within(menu()).getByRole('grid', { name: /^Pick the first day, November 2026/ });
  expect(document.activeElement).toBe(within(first).getByRole('button', { name: /November 5,/ }));
  await user.keyboard('{ArrowRight}{Enter}');
  // The 6th is the first day now; the grid asks for the last one and holds the focus.
  const last = within(menu()).getByRole('grid', { name: /^Pick the last day/ });
  expect(last).toContainElement(document.activeElement as HTMLElement);
  expect(within(menu()).getByRole('radio', { name: 'From Nov 6' })).toBeInTheDocument();
});

test('the days between the ends are marked and said', async () => {
  const { user } = renderMenu({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-09T23:00:00Z'),
  });
  await user.click(field());
  const between = within(menu()).getByRole('button', { name: /November 7, 2026, in the range/ });
  expect(between).toHaveAttribute('data-between');
  expect(within(menu()).getByRole('button', { name: /November 5, 2026$/ })).not.toHaveAttribute(
    'data-between',
  );
});

test('an end before the start keeps the button off and says why on the end time', async () => {
  const { user } = renderMenu({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-05T23:00:00Z'),
  });
  await user.click(field());
  fireEvent.change(within(menu()).getByLabelText('Start time (optional)'), {
    target: { value: '12:00' },
  });
  fireEvent.change(within(menu()).getByLabelText('End time (optional)'), {
    target: { value: '11:00' },
  });
  expect(within(menu()).getByRole('button', { name: 'Show these days' })).toBeDisabled();
  expect(within(menu()).getByText('The end must be after the start.')).toBeInTheDocument();
});

test('times are typed on the box clock, 12-hour words too', async () => {
  const { onChange, user } = renderMenu({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-05T23:00:00Z'),
  });
  await user.click(field());
  fireEvent.change(within(menu()).getByLabelText('Start time (optional)'), {
    target: { value: '8:00 PM' },
  });
  await user.click(within(menu()).getByRole('button', { name: 'Show these days' }));
  expect(onChange).toHaveBeenLastCalledWith({
    from: Date.parse('2026-11-05T19:00:00Z'),
    to: Date.parse('2026-11-05T23:00:00Z'),
  });
});

test('a range across a new year says both years', () => {
  renderMenu({
    from: Date.parse('2026-12-29T23:00:00Z'),
    to: Date.parse('2027-01-02T23:00:00Z'),
  });
  expect(field()).toHaveTextContent(/2026.*2027/);
});

test('on a phone the time menu is a bottom sheet', async () => {
  stubViewportWidth(375);
  const { user } = renderMenu();
  await user.click(field());
  expect(document.querySelector('[data-popover]')).toBeNull();
  expect(menu()).toBeInTheDocument();
  expect(within(menu()).getByRole('button', { name: 'Show these days' })).toBeInTheDocument();
});
