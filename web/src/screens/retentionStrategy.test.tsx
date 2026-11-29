import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { getResetButton } from '../test/settingReset';
import { applyThemeChoice } from '../theme';
import { openSpaceSplit } from '../test/spaceSplit';
import { Settings } from './Settings';

/*
 * The retention strategy: "Automatic (by space)" with its slider, and "Fixed days"
 * as it was. The mock shares the space limit the way the recorder does, so the estimates are real
 * arithmetic on the cameras' bitrates.
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

afterEach(() => {
  applyThemeChoice('system');
});

function renderSettings(box: MockControlPlane = createMockControlPlane()) {
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { calls, box };
}

const retention = async () =>
  openSpaceSplit(await screen.findByRole('form', { name: 'Retention' }));

/** "Storage per camera" under the storage bar, opened when closed (it remembers being open), and its table. */
async function perCamera(form: HTMLElement): Promise<HTMLElement> {
  const toggle = await within(form).findByRole('button', { name: 'Storage per camera' });
  if (toggle.getAttribute('aria-expanded') !== 'true') fireEvent.click(toggle);
  return within(form).findByRole('table', { name: 'Storage per camera' });
}
/** Moves the split handle by arrow keys: the draft follows each press. */
function nudge(handle: HTMLElement, key: string, times: number) {
  for (let i = 0; i < times; i++) fireEvent.keyDown(handle, { key });
}
const value = (handle: HTMLElement) => handle.getAttribute('aria-valuenow');
const slider = (form: HTMLElement) => within(form).getByRole('slider', { name: 'HQ share' });

test('the default is the automatic retention, with the slider at thirty percent and the grid in place of the days', async () => {
  renderSettings();
  const form = await retention();

  const choice = within(form).getByRole('radiogroup', { name: 'Keep footage' });
  expect(within(choice).getByRole('radio', { name: 'Automatic (by space)' })).toBeChecked();
  expect(within(choice).getByRole('radio', { name: 'Fixed days' })).not.toBeChecked();
  const share = slider(form);
  expect(value(share)).toBe('30');
  expect(share).toHaveAttribute('aria-valuemin', '10');
  expect(share).toHaveAttribute('aria-valuemax', '90');

  // The days are not shown: the grid's cells say what is kept (retention grid plan, Task 6).
  expect(within(form).queryByRole('spinbutton', { name: 'Total days' })).toBeNull();
  expect(
    within(form).getByRole('button', { name: /^Continuous, low quality: As space allows/ }),
  ).toBeVisible();
  expect(within(form).getByText('Cameras with their own retention override these.')).toBeVisible();
});

test('the slider reads out its value, and the timeline previews what it keeps', async () => {
  renderSettings();
  const form = await retention();
  const share = slider(form);
  expect(share.getAttribute('aria-valuetext')).toBe('30% high quality');
  // Look C (Task 7): the timeline above is the one estimate, previewed from the draft.
  const limit = (cell: string) =>
    Number(
      form
        .querySelector(`[data-lane="${cell === 'regularHigh' ? 'high' : 'low'}"]`)
        ?.getAttribute('data-regular-limit'),
    );
  await waitFor(() => {
    expect(limit('regularHigh')).toBeGreaterThan(0);
  });
  const high30 = limit('regularHigh');
  const low30 = limit('regularLow');

  nudge(share, 'ArrowRight', 6);

  expect(value(share)).toBe('60');
  expect(share.getAttribute('aria-valuetext')).toBe('60% high quality');
  // By time, a larger share keeps high quality for a bigger part of a shorter history.
  expect(limit('regularHigh')).toBeGreaterThan(high30);
  expect(limit('regularLow')).toBeLessThan(low30);
});

test('the table gives each camera its high and low quality history and its oldest footage', async () => {
  // Event mode off, so the table has no event columns.
  renderSettings(createMockControlPlane(Date.now(), { eventMode: 'off' }));
  const form = await retention();

  const table = await perCamera(form);

  // Names, not ids; the rows arrive with the health, so wait for them.
  expect(await within(table).findByRole('cell', { name: /^Gate/ })).toBeInTheDocument();
  // The figures follow once each camera's settings are read.
  await waitFor(() => {
    expect(within(table).getAllByRole('cell', { name: /\d of \d/ }).length).toBeGreaterThan(0);
  });
  const rows = within(table).getAllByRole('row').slice(1);
  expect(rows.length).toBeGreaterThan(1);
  // No Actions column: an admin deletes a deleted camera's footage from its name's cell.
  expect(
    within(table)
      .getAllByRole('columnheader')
      .map((header) => header.textContent),
  ).toEqual(['Camera', 'HQ', 'LQ', 'Oldest footage']);
  for (const row of rows) {
    const cells = within(row)
      .getAllByRole('cell')
      .map((cell) => cell.textContent);
    // The size, and how long it lasts or the state the history table said.
    for (const cell of [cells[1], cells[2]]) {
      expect(cell).toMatch(
        /^(\d[\d.]* [KMGT]?B, (\d+ of \d+ [hd]|\d+ [hd] of (up to )?\d+ [hd]|(up to )?\d+ [hd]|not recording|goes first for space)|–)$/,
      );
    }
  }
});

test("a deleted camera's footage says it goes first for space, not that it is estimating", async () => {
  renderSettings();
  const form = await retention();
  const table = await perCamera(form);

  const row = (await within(table).findByRole('cell', { name: /^Bakery/ })).closest('tr');
  if (row === null) throw new Error('no row');
  const cells = within(row)
    .getAllByRole('cell')
    .map((cell) => cell.textContent);
  expect(cells[1]).toMatch(/, goes first for space$/);
  expect(cells[2]).toMatch(/, goes first for space$/);
});

test('choosing Fixed days shows the days as they were in the grid, and saves the strategy', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();

  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByRole('radio', {
      name: 'Fixed days',
    }),
  );

  expect(within(form).queryByRole('slider')).toBeNull();
  const grid = within(form).getByRole('group', { name: 'Kept footage' });
  expect(
    within(grid).getByRole('button', { name: /^Continuous, low quality: Up to 30 days/ }),
  ).toBeEnabled();
  // Presets fill Automatic cells only (Q7).
  expect(within(grid).queryByRole('radiogroup', { name: 'Preset' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.strategy":"days"},"revision":1}',
  );
  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
});

test('the share is saved with the other settings, and Reset returns it to the default', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();

  nudge(slider(form), 'ArrowRight', 3);
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.high_quality_share":45},"revision":1}',
  );
  await user.click(
    await waitFor(() => getResetButton(form, 'HQ split', /^Reset HQ share to default: /)),
  );
  expect(value(slider(form))).toBe('30');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/settings {"inherit":["retention.high_quality_share"],"revision":2}',
  );
});

test('the age limit is a switch with a number: off is no limit, on starts at a year', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  const limit = within(form).getByRole('switch', { name: 'Never keep footage longer than' });
  expect(limit).toHaveAttribute('aria-checked', 'false');
  expect(within(form).queryByRole('spinbutton', { name: 'Age limit in days' })).toBeNull();

  await user.click(limit);

  const days = within(form).getByRole('spinbutton', { name: 'Age limit in days' });
  expect(days).toHaveValue(365);
  await user.clear(days);
  await user.type(days, '90');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.max_days":90},"revision":1}',
  );

  await user.click(limit);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.max_days":null},"revision":2}',
  );
});

test('an age limit outside one to 3650 days is refused at the field', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();
  await user.click(within(form).getByRole('switch', { name: 'Never keep footage longer than' }));
  const days = within(form).getByRole('spinbutton', { name: 'Age limit in days' });

  await user.clear(days);
  await user.type(days, '4000');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await within(form).findByText('Must be between 1 and 3650 days.')).toBeInTheDocument();
});

async function openGate(user: ReturnType<typeof userEvent.setup>) {
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  return {
    panel,
    form: openSpaceSplit(await within(panel).findByRole('form', { name: 'Gate settings' })),
  };
}

test('a camera overrides the share and the age limit, and the days it does not use are not shown', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  window.location.hash = '#/settings/cameras';
  const { panel, form } = await openGate(user);
  expect(within(form).queryByRole('spinbutton', { name: 'Total days' })).toBeNull();
  const share = slider(form);
  expect(value(share)).toBe('30');
  // The camera's own timeline is its estimate (look C, Task 7).
  expect(within(form).getByRole('img', { name: /^Kept footage over time/ })).toBeVisible();
  expect(share).toHaveAccessibleDescription(expect.stringContaining('Follows the global setting'));

  nudge(share, 'ArrowRight', 8);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"retention.high_quality_share":70},"revision":1}',
  );
  expect(await within(form).findByText(/Set for this camera/)).toBeInTheDocument();
  await user.click(getResetButton(form, 'HQ split', /^Use the global value for HQ share: /));
  expect(value(slider(form))).toBe('30');
});

test('a camera follows the box when it is on the fixed days: it shows the days, not the slider', async () => {
  const user = userEvent.setup();
  renderSettings(createMockControlPlane(Date.now(), { retentionStrategy: 'days' }));
  window.location.hash = '#/settings/cameras';
  const { form } = await openGate(user);

  expect(
    within(form).getByRole('button', { name: /^Continuous, low quality: Up to 30 days/ }),
  ).toBeEnabled();
  expect(within(form).getByText('Fixed days, set on the Retention page')).toBeInTheDocument();
  expect(within(form).queryByRole('slider')).toBeNull();
  expect(within(form).queryByRole('switch', { name: 'Never keep footage longer than' })).toBeNull();
});

test('a camera on the automatic retention shows the same grid as the global page, with no fixed-day disclosure', async () => {
  const user = userEvent.setup();
  renderSettings();
  const { form } = await openGate(user);

  const grid = within(form).getByRole('group', { name: 'Kept footage' });
  expect(within(grid).getByRole('radiogroup', { name: 'Preset' })).toBeInTheDocument();
  expect(
    within(form).queryByRole('button', { name: 'Show fixed-day settings (kept, not in use)' }),
  ).toBeNull();
});

test("the strategy is the box's: the camera panel does not offer it", async () => {
  const user = userEvent.setup();
  renderSettings();
  const { form } = await openGate(user);

  expect(within(form).queryByRole('radiogroup', { name: 'Keep footage' })).toBeNull();
});
