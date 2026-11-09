import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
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
