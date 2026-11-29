import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { applyThemeChoice } from '../theme';
import { openSpaceSplit } from '../test/spaceSplit';
import { stubViewportWidth } from '../test/viewport';
import { Settings } from './Settings';

/*
 * The cameras share the disk by the same history or the same space, and the split between
 * high and low quality is by time or by space. The mock works the figures with the recorder's arithmetic.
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
  vi.unstubAllGlobals();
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

/** The Retention form as it opens: Space split stays closed. */
const closedRetention = () => screen.findByRole('form', { name: 'Retention' });

test('how cameras share the disk is a row of its own, in sight with Space split closed', async () => {
  renderSettings();
  const form = await closedRetention();

  const toggle = within(form).getByRole('button', { name: 'Space split' });
  expect(toggle).toHaveAttribute('aria-expanded', 'false');
  const sharing = await within(form).findByRole('radiogroup', { name: 'Cameras' });
  expect(sharing).toBeVisible();
  expect(within(sharing).getByRole('radio', { name: 'Same days' })).toBeChecked();
  expect(within(sharing).getByRole('radio', { name: 'Same space' })).not.toBeChecked();
  // Under the Kept footage grid, above Space split.
  expect(sharing.compareDocumentPosition(toggle) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

test('on a wide window the Cameras row is one of the grid list: its control on the right edge, a hairline above, the same inset', async () => {
  stubViewportWidth(1440);
  renderSettings();
  const form = await closedRetention();
  await within(form).findByRole('radiogroup', { name: 'Cameras' });

  const row = form.querySelector<HTMLElement>('[data-setting-row="retention.camera_sharing"]');
  // A compact row: the label on the left, the control in one right column on the row's right edge.
  expect(row?.classList.contains('compact')).toBe(true);
  // Its item draws the grid rows' hairline above and their 8 px inset on both sides (jsdom reads no var() border).
  expect(row?.parentElement?.classList.contains('keptListRow')).toBe(true);
  const rule = /\.keptListRow\s*\{([^}]*)\}/.exec(
    readFileSync(join(__dirname, 'settings/settings.module.css'), 'utf8'),
  )?.[1];
  expect(rule).toMatch(/padding-inline:\s*var\(--space-2\);/);
  expect(rule).toMatch(/border-top:\s*var\(--border-width\) solid var\(--color-border\);/);
});

test('the Cameras row explains both choices in its tip, one line each', async () => {
  renderSettings();
  const form = await closedRetention();
  await within(form).findByRole('radiogroup', { name: 'Cameras' });

  const tip = within(form).getByRole('button', { name: 'More about Cameras' });
  const text = document.getElementById(tip.getAttribute('aria-describedby') ?? '')?.textContent;
  expect(text).toContain(
    'Same days: every camera keeps the same number of days; busy cameras get more space.',
  );
  expect(text).toContain(
    'Same space: every camera gets the same space; busy cameras keep fewer days.',
  );
});

test('choosing Same space saves retention.camera_sharing for every camera', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await closedRetention();
  const sharing = await within(form).findByRole('radiogroup', { name: 'Cameras' });

  await user.click(within(sharing).getByRole('radio', { name: 'Same space' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.camera_sharing":"equal_space"},"revision":1}',
  );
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

/** The Low quality column of the history table, one text per row, once the rows are there. */
async function lowColumn(form: HTMLElement): Promise<string[]> {
  const table = await perCamera(form);
  await within(table).findByRole('cell', { name: /^Gate/ });
  return within(table)
    .getAllByRole('row')
    .slice(1)
    .map((row) => within(row).getAllByRole('cell')[2]?.textContent ?? '');
}

test('the box offers how cameras share the disk and how quality is split, by default the same history and by time', async () => {
  renderSettings();
  const form = await retention();

  const sharing = within(form).getByRole('radiogroup', { name: 'Cameras' });
  expect(within(sharing).getByRole('radio', { name: 'Same days' })).toBeChecked();
  expect(within(sharing).getByRole('radio', { name: 'Same space' })).not.toBeChecked();
  const split = within(form).getByRole('radiogroup', { name: 'The quality split' });
  expect(within(split).getByRole('radio', { name: 'By time' })).toBeChecked();
  expect(within(split).getByRole('radio', { name: 'By space' })).not.toBeChecked();
});

test('the split control speaks of the history by time and of the space by space', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();

  expect(within(form).getByText('High quality for 30% of the history')).toBeVisible();
  fireEvent.keyDown(within(form).getByRole('slider', { name: 'History or quality' }), {
    key: 'ArrowRight',
  });
  expect(within(form).getByText('High quality for 35% of the history')).toBeVisible();

  await user.click(within(form).getByRole('radio', { name: 'By space' }));

  expect(within(form).queryByText(/of the history$/)).toBeNull();
  expect(within(form).getByText('High quality for 35% of the space')).toBeVisible();
  expect(within(form).getByRole('slider', { name: 'History or quality' })).toBeInTheDocument();
});

test('under the same history with a split by time every camera shows the same low quality days', async () => {
  renderSettings();
  const form = await retention();

  // What fits after each size ("12 of 38 d", or "38 d" at the limit): the sizes differ, the days do not.
  const low = (await lowColumn(form))
    .filter((text) => /, .*\d+ [hd]$/.test(text))
    .map((text) =>
      (text.split(', ')[1] ?? '')
        .split(' of ')
        .at(-1)
        ?.replace(/^(\d+)$/, '$1 d'),
    );

  expect(low.length).toBeGreaterThan(1);
  expect(new Set(low).size).toBe(1);
});

test('a camera with a split of its own wears the own setting tag', async () => {
  const box = createMockControlPlane();
  await box.fetch('api/v1/devices/gate/settings', {
    method: 'PATCH',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ values: { 'retention.quality_split': 'space' }, revision: 1 }),
  });
  renderSettings(box);
  const form = await retention();

  const table = await perCamera(form);
  const gate = await within(table).findByRole('cell', { name: /^Gate/ });

  expect(await within(gate).findByText('own setting')).toBeVisible();
  const others = within(table)
    .getAllByRole('cell', { name: /own setting/ })
    .map((cell) => cell.textContent);
  expect(others).toHaveLength(1);
});

test('a deleted camera whose footage is still there is named as it was and wears the deleted tag', async () => {
  const { calls } = renderSettings();
  const form = await retention();

  const table = await perCamera(form);
  const bakery = await within(table).findByRole('cell', { name: /^Bakery/ });

  expect(within(bakery).getByText('deleted')).toBeVisible();
  expect(within(table).getAllByText('deleted')).toHaveLength(1);
  // It has no settings left to read an override from.
  expect(calls.filter((call) => call.includes('devices/bakery'))).toEqual([]);
});

test('the camera panel can override the split, and the sharing is not offered there', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const { panel, form } = await openGate(user);

  expect(within(form).queryByRole('radiogroup', { name: 'Cameras' })).toBeNull();
  expect(within(form).queryByRole('radio', { name: 'Same days' })).toBeNull();
  const split = within(form).getByRole('radiogroup', { name: 'The quality split' });
  expect(within(split).getByRole('radio', { name: 'By time' })).toBeChecked();

  await user.click(within(split).getByRole('radio', { name: 'By space' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"retention.quality_split":"space"},"revision":1}',
  );
});

/** The history table's header words and each row's cells, once Gate's row is there. */
async function historyTable(form: HTMLElement) {
  const table = await perCamera(form);
  await within(table).findByRole('cell', { name: /^Gate/ });
  // A header's words, without its (i) tip's.
  const headers = within(table)
    .getAllByRole('columnheader')
    .map((header) => header.textContent.replace(/The event footage.*$/, ''));
  const row = (name: RegExp) =>
    within(within(table).getByRole('cell', { name }).closest('tr') as HTMLElement)
      .getAllByRole('cell')
      .map((cell) => cell.textContent);
  return { headers, row };
}

test('with the event mode off everywhere the history table has no event columns', async () => {
  renderSettings();

  const { headers } = await historyTable(await retention());

  // An admin deletes the deleted camera's footage from its name's cell (Bakery, in the mock): no Actions column.
  expect(headers).toEqual(['Camera', 'HQ', 'LQ', 'Oldest footage']);
});

test('the history table gives the event footage each camera keeps of each quality and how far back it reaches, and a dash for none kept', async () => {
  const box = createMockControlPlane();
  await box.fetch('api/v1/settings', {
    method: 'PATCH',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({
      values: { 'retention.event_mode': 'days', 'retention.event_quality': 'hq' },
      revision: 1,
    }),
  });
  renderSettings(box);

  const { headers, row } = await historyTable(await retention());

  expect(headers).toEqual(['Camera', 'HQ', 'LQ', 'Events HQ', 'Events LQ', 'Oldest footage']);
  const gate = row(/^Gate/);
  expect(gate[3]).toMatch(/^\d[\d.]* [KMGT]?B, (\S+ of )?(up to )?\d+ [hd]$/);
  // High quality only: the low quality events are not kept.
  expect(gate[4]).toBe('None');
  // A deleted camera's event footage is kept by no mode.
  expect(row(/^Bakery/).slice(3, 5)).toEqual(['None', 'None']);
});
