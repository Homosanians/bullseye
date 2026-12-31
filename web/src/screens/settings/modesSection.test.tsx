import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { ModesView } from '../../api/types';
import { renderApi } from '../../test/apiSettings';
import { ModesSection, scheduleToWeek, weekToSchedule } from './ModesSection';

function view(schedule: string[] | null): ModesView {
  return {
    active: { mode: 'home', reason: 'schedule', until: null },
    modes: [
      { id: 'home', builtIn: true },
      { id: 'away', builtIn: true },
    ],
    schedule,
    manual: null,
    nextChange: null,
  };
}

const ALL_HOME = Array.from({ length: 168 }, () => 'home');
/** Away on Monday 00:00 only. */
const MONDAY_MIDNIGHT_AWAY = ['away', ...ALL_HOME.slice(1)];

function setup(
  first: ModesView,
  saveModeSchedule = vi.fn((hours: string[] | null) => Promise.resolve(view(hours))),
) {
  const api = {
    getModes: vi.fn(() => Promise.resolve(first)),
    saveModeSchedule,
  } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <ModesSection />
    </ApiContext>,
  );
  return { saveModeSchedule };
}

test('paints Away hours and saves', async () => {
  const { saveModeSchedule } = setup(view(null));
  expect(await screen.findByText('Painted hours are Away')).toBeInTheDocument();
  const save = screen.getByRole('button', { name: 'Save' });
  expect(save).toBeDisabled();

  const cell = screen.getByRole('gridcell', { name: 'Monday 00:00' });
  cell.focus();
  fireEvent.keyDown(cell, { key: ' ' });
  expect(cell).toHaveAttribute('aria-selected', 'true');
  expect(save).toBeEnabled();

  await userEvent.click(save);

  expect(saveModeSchedule).toHaveBeenCalledTimes(1);
  const sent = saveModeSchedule.mock.calls[0]?.[0];
  expect(sent).toHaveLength(168);
  expect(sent).toEqual(MONDAY_MIDNIGHT_AWAY);
  // Saved: off until the next edit, and the grid shows what Bullseye kept.
  await waitFor(() => {
    expect(save).toBeDisabled();
  });
  expect(screen.getByRole('gridcell', { name: 'Monday 00:00' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
});

test('empty grid saves no schedule', async () => {
  const { saveModeSchedule } = setup(view(MONDAY_MIDNIGHT_AWAY));
  const cell = await screen.findByRole('gridcell', { name: 'Monday 00:00' });
  expect(cell).toHaveAttribute('aria-selected', 'true');

  cell.focus();
  fireEvent.keyDown(cell, { key: 'Enter' });
  await userEvent.click(screen.getByRole('button', { name: 'Save' }));

  expect(saveModeSchedule).toHaveBeenCalledWith(null);
});

test('a refused save keeps the hours, marks the button and the grid', async () => {
  const refused = new ApiError({
    type: 'urn:bullseye:problem:validation',
    title: 'Some values are not valid',
    status: 422,
    detail: 'Choose one of: home, away.',
  });
  setup(
    view(null),
    vi.fn(() => Promise.reject(refused)),
  );
  const cell = await screen.findByRole('gridcell', { name: 'Monday 00:00' });
  cell.focus();
  fireEvent.keyDown(cell, { key: ' ' });
  const save = screen.getByRole('button', { name: 'Save' });

  await userEvent.click(save);

  await waitFor(() => {
    expect(save).toHaveAttribute('data-save-failed');
  });
  expect(save).toHaveAttribute('title', 'Choose one of: home, away.');
  expect(screen.getByRole('grid')).toHaveAttribute('data-invalid', 'true');
  expect(cell).toHaveAttribute('aria-selected', 'true');
});

test('the schedule and the grid agree: painted is Away, none painted is no schedule', () => {
  expect(scheduleToWeek(null)).toEqual(Array.from({ length: 7 }, () => '0'.repeat(24)));
  expect(weekToSchedule(scheduleToWeek(null))).toBeNull();
  const week = scheduleToWeek(MONDAY_MIDNIGHT_AWAY);
  expect(week[0]?.startsWith('1')).toBe(true);
  expect(weekToSchedule(week)).toEqual(MONDAY_MIDNIGHT_AWAY);
  // Sunday 23:00 is the last hour.
  const sunday = [...ALL_HOME.slice(0, 167), 'away'];
  expect(scheduleToWeek(sunday)[6]?.endsWith('1')).toBe(true);
});

test('no middle dot', async () => {
  setup(view(MONDAY_MIDNIGHT_AWAY));
  await screen.findByText('Painted hours are Away');
  expect(document.body.textContent).not.toContain('·');
});

test('the tokens of programs are not here: a link leads to where they are', async () => {
  window.location.hash = '#/settings/modes';
  renderApi();

  const link = await screen.findByRole('link', { name: 'Settings › API' });
  expect(link).toHaveAttribute('href', '#/settings/api');
  expect(screen.queryByText('Automation tokens')).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'New token' })).not.toBeInTheDocument();
});
