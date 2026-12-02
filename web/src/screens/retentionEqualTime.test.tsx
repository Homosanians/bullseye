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
import { cssClass } from '../test/cssClass';
import rowStyles from '../components/SettingRow.module.css';
import settingsStyles from './settings/settings.module.css';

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

test('how cameras share the disk is the row right under Keep footage, in sight with Space split closed', async () => {
  renderSettings();
  const form = await closedRetention();

  const toggle = within(form).getByRole('button', { name: 'Space split' });
  expect(toggle).toHaveAttribute('aria-expanded', 'false');
  const sharing = await within(form).findByRole('radiogroup', { name: 'Cameras' });
  expect(sharing).toBeVisible();
  expect(within(sharing).getByRole('radio', { name: 'Same days' })).toBeChecked();
  expect(within(sharing).getByRole('radio', { name: 'Same space' })).not.toBeChecked();
  // The whole before the part: the mode, then the cameras, then the kept footage rows, then the split.
  const rows = [...form.querySelectorAll<HTMLElement>('[data-setting-row]')].map(
    (row) => row.dataset.settingRow,
  );
  expect(rows.indexOf('retention.camera_sharing')).toBe(rows.indexOf('retention.strategy') + 1);
  const grid = within(form).getByRole('group', { name: 'Kept footage' });
  expect(sharing.compareDocumentPosition(grid) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

test('on a wide window the Cameras row lines up with Keep footage: the same columns and control edge', async () => {
  stubViewportWidth(1440);
  renderSettings();
  const form = await closedRetention();
  await within(form).findByRole('radiogroup', { name: 'Cameras' });

  const keep = form.querySelector<HTMLElement>('[data-setting-row="retention.strategy"]');
  const row = form.querySelector<HTMLElement>('[data-setting-row="retention.camera_sharing"]');
  // A form row as Keep footage is: the same parent, the same placement, neither a compact list item.
  expect(row?.parentElement).toBe(keep?.parentElement);
  expect(row?.dataset.placement).toBe(keep?.dataset.placement);
  expect(row?.classList.contains(cssClass(rowStyles, 'compact'))).toBe(false);
  expect(keep?.classList.contains(cssClass(rowStyles, 'compact'))).toBe(false);
});

test('the Cameras row is not there under Fixed days', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await closedRetention();
  await within(form).findByRole('radiogroup', { name: 'Cameras' });

  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByRole('radio', {
      name: 'By time',
    }),
  );
  expect(within(form).queryByRole('radiogroup', { name: 'Cameras' })).toBeNull();
  expect(form.querySelector('[data-setting-row="retention.camera_sharing"]')).toBeNull();
});

test('a camera panel has no Cameras row', async () => {
  const user = userEvent.setup();
  renderSettings();
  const { form } = await openGate(user);
  await within(form).findByRole('radiogroup', { name: 'HQ split' });
  expect(within(form).queryByRole('radiogroup', { name: 'Cameras' })).toBeNull();
});

test('on a wide window the slider is part of the HQ split row, in its right control column, with its muted line', async () => {
  stubViewportWidth(1440);
  renderSettings();
  const form = await retention();

  const split = await within(form).findByRole('radiogroup', { name: 'HQ split' });
  const row = split.closest<HTMLElement>('[data-setting-row]');
  expect(row?.dataset.settingRow).toBe('retention.quality_split');
  expect(row?.dataset.placement).toBe('right');
  const control = row?.querySelector<HTMLElement>(`.${cssClass(rowStyles, 'control')}`) ?? null;
  const slider = within(form).getByRole('slider', { name: 'HQ share' });
  expect(control?.contains(slider)).toBe(true);
  expect(control?.contains(split)).toBe(true);
  expect(within(row ?? form).getByText('HQ keeps 30% of time')).toBeVisible();
  expect(within(split).getByRole('radio', { name: 'By time' })).toBeChecked();
  // No heading of its own any more.
  expect(within(form).queryByText('History or quality')).toBeNull();
});

test('in the HQ split row the segmented control hugs its options while the slider takes the column', async () => {
  stubViewportWidth(1440);
  renderSettings();
  const form = await retention();
  const split = await within(form).findByRole('radiogroup', { name: 'HQ split' });
  // The control column's group (jsdom lays nothing out: its rules are read from the stylesheet).
  expect(split.parentElement?.classList.contains(cssClass(settingsStyles, 'hqSplit'))).toBe(true);
  const css = readFileSync(join(__dirname, 'settings/settings.module.css'), 'utf8');
  const rule = (name: string) => new RegExp(`\\.${name}\\s*\\{([^}]*)\\}`).exec(css)?.[1] ?? '';
  // Not stretched across the column: the column's children start at its left and keep their own width.
  expect(rule('hqSplit')).toMatch(/align-items:\s*flex-start;/);
  // The slider's line is the one that takes the column's full width.
  const share = form.querySelector('[data-setting-path="retention.high_quality_share"]');
  expect(share?.classList.contains(cssClass(settingsStyles, 'hqShare'))).toBe(true);
  expect(rule('hqShare')).toMatch(/align-self:\s*stretch;/);
});

test("Space split says the split in its summary and explains each camera's space in its tip", async () => {
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.event_mode': 'share' },
  });
  renderSettings(box);
  const form = await closedRetention();

  expect(await within(form).findByText('HQ by time 30%, events 20%')).toBeVisible();
  const tip = within(form).getByRole('button', { name: 'More about Space split' });
  const text = document.getElementById(tip.getAttribute('aria-describedby') ?? '')?.textContent;
  expect(text).toContain(
    "Each camera's space: Events share for events older than continuous footage; the rest is continuous footage.",
  );
  expect(text).toContain(
    'HQ split: how much of continuous footage stays in high quality, by space or by time.',
  );
  openSpaceSplit(form);
  expect(within(form).getByRole('spinbutton', { name: 'Events share' })).toBeVisible();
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
  expect(text).toContain('A row set to Up to gives the space it frees to the other cameras.');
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
  const split = within(form).getByRole('radiogroup', { name: 'HQ split' });
  expect(within(split).getByRole('radio', { name: 'By time' })).toBeChecked();
  expect(within(split).getByRole('radio', { name: 'By space' })).not.toBeChecked();
});

test('under the slider a muted line says the HQ part: of time By time, of space By space', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();

  expect(within(form).getByText('HQ keeps 30% of time')).toBeVisible();
  fireEvent.keyDown(within(form).getByRole('slider', { name: 'HQ share' }), {
    key: 'ArrowRight',
  });
  expect(within(form).getByText('HQ keeps 35% of time')).toBeVisible();

  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'HQ split' })).getByRole('radio', {
      name: 'By space',
    }),
  );

  expect(within(form).queryByText(/of time$/)).toBeNull();
  expect(within(form).getByText('HQ keeps 35% of space')).toBeVisible();
  expect(within(form).getByRole('slider', { name: 'HQ share' })).toBeInTheDocument();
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
  const split = within(form).getByRole('radiogroup', { name: 'HQ split' });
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
  renderSettings(createMockControlPlane(Date.now(), { eventMode: 'off' }));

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
