import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore, type ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext, useApi } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { PLATES_MODULE } from '../api/mockPhase1f';
import { MOCK_SETTINGS } from '../api/mockSettings';
import { settingDefault } from '../api/settingDefaults';
import type { ModuleInfo, SettingData, Settings as SettingsAnswer } from '../api/types';
import { kindLabel } from '../events/eventWords';
import { AsAdmin } from '../test/asAdmin';
import { applyThemeChoice } from '../theme';
import { SECTIONS, Settings, STORAGE_TABS } from './Settings';
import { SECTION_PATHS } from './settings/sections';
import { useSettingsScope } from './settings/useSettingsScope';
import { CardView } from './settings/search/SearchResults';
import {
  CARD_IDS,
  CATALOG,
  SEARCH_CARDS,
  moduleEntries,
  searchCardOf,
  cardPlace,
  entryHolds,
  type CardId,
  type CatalogEntry,
} from './settings/search/catalog';
import { words } from './settings/search/match';
import { requestSearch } from './settings/search/shortcut';

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

/** The screen with the path the shell would give it, from the address. */
function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } });

/**
 * Values that reveal every row a choice can reveal: the hold window (Events only), the
 * high-quality days, the event days, the write queue size, the space limit size, and the kinds of
 * a counted source.
 */
const REVEALING: Readonly<Record<string, SettingData>> = {
  'recording.mode': 'events_only',
  'retention.tiered': true,
  'retention.event_mode': 'share',
  'retention.event_quality_own': true,
  'storage.write_queue_budget_bytes': 128 * 1024 * 1024,
  'storage.space_limit_bytes': 500e9,
  'clock.sync': 'ntp',
  // Bullseye's motion events, which reveal the motion event sensitivity.
  'events.record.server_motion.motion': true,
  // The plates module on, which draws its own rows under its switch.
  'analysis.plates': true,
  // Weaker detections kept, which reveals the floor under its switch.
  'detection.keep_weak': true,
  // Automatic updates installing, which reveals the window and the wait under the choice.
  'updates.auto': 'install',
};

/** The event footage in the days mode: the grid's event cells hold its days, and no share rows are drawn. */
const REVEALING_DAYS: Readonly<Record<string, SettingData>> = {
  ...REVEALING,
  'retention.event_mode': 'days',
};
/**
 * The entries a page draws here: all but the faces module's, which the box does not have here
 * (`faceRecognition.test.tsx` draws its row with a faces module that is on).
 */
/** The module rows the box of these tests has: plates' switch, and its rows while it is on (REVEALING). */
const PLATES_ON = { ...PLATES_MODULE, on: true, onCameras: [], state: 'on' } satisfies ModuleInfo;
const MODULE_DRAWN = moduleEntries([PLATES_ON]);
const DRAWN = [...CATALOG.filter((entry) => entry.module !== 'faces'), ...MODULE_DRAWN];

function renderSettings(
  values?: Readonly<Record<string, SettingData>>,
  ui: ReactNode = <Routed />,
  strategy?: 'space' | 'days',
  /** The stored settings have parts that cannot be read. */
  unreadable = false,
) {
  const box = createMockControlPlane(Date.now(), strategy ? { retentionStrategy: strategy } : {});
  const calls: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    calls.push(`${method} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim());
    // The places plates learned are the box's data, drawn as rows when they come, not settings the index could know.
    if (method === 'GET' && /plates\/static-places(\?|$)/.test(input)) return json({ items: [] });
    const answer = await box.fetch(input, init);
    // A module switched on by the values is on in the module list too.
    if (method === 'GET' && input.replace(/^api\/v1\//, '') === 'modules' && values) {
      const modules = (await answer.json()) as ModuleInfo[];
      return json(
        modules.map((module) =>
          values[module.switch] === true ? { ...module, on: true, state: 'on' } : module,
        ),
      );
    }
    if (
      (!values && !unreadable) ||
      method !== 'GET' ||
      input.replace(/^api\/v1\//, '') !== 'settings'
    ) {
      return answer;
    }
    const settings = (await answer.json()) as SettingsAnswer;
    return json({
      ...settings,
      ...(unreadable ? { unreadable: true } : {}),
      values: settings.values.map((value) =>
        values && value.path in values
          ? { ...value, value: values[value.path], source: 'global' }
          : value,
      ),
    });
  };
  render(<ApiContext value={createApiClient({ fetch })}>{ui}</ApiContext>);
  return { calls };
}

const go = (hash: string) => {
  act(() => {
    window.location.hash = hash;
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
};

const field = () => screen.getByRole('searchbox', { name: 'Search settings' });
const results = () => screen.findByRole('list', { name: 'Settings found' });
const cards = async () => within(await results()).getAllByRole('listitem');
/** What the page's polite live regions say now. */
const statuses = () => screen.getAllByRole('status').map((region) => region.textContent);

beforeEach(() => {
  window.location.hash = '#/settings/general';
});

afterEach(() => {
  applyThemeChoice('system');
});

describe('opening the search', () => {
  test('the field is over the menu, before General', async () => {
    renderSettings();
    const menu = screen.getByRole('navigation', { name: 'Settings' });
    const search = within(menu).getByRole('search');
    const general = within(menu).getByRole('link', { name: 'General' });
    expect(search.compareDocumentPosition(general) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(within(search).getByRole('searchbox')).toHaveAttribute(
      'aria-keyshortcuts',
      'Control+K Meta+K',
    );
    await screen.findByRole('form', { name: 'General' });
  });

  test('Ctrl+K (asked by the shell) puts the focus in the field, its words selected', async () => {
    renderSettings();
    await screen.findByRole('form', { name: 'General' });
    act(() => {
      requestSearch();
    });
    expect(field()).toHaveFocus();
  });

  test('a search asked for before the settings came takes the focus when they come', async () => {
    requestSearch();
    renderSettings();
    await screen.findByRole('form', { name: 'General' });
    expect(field()).toHaveFocus();
  });

  test('typing keeps the query in the address without a history entry per key', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/recording';
    renderSettings();
    await screen.findByRole('form', { name: 'Recording' });
    const before = window.history.length;
    await user.type(field(), 'disk');
    expect(window.location.hash).toBe('#/settings/recording?q=disk');
    expect(window.history.length).toBe(before);
    await user.type(field(), ' too low');
    expect(window.location.hash).toBe('#/settings/recording?q=disk%20too%20low');
  });

  test('an address with a query opens the search with it', async () => {
    window.location.hash = '#/settings?q=audio';
    renderSettings();
    expect(field()).toHaveValue('audio');
    expect(await cards()).not.toHaveLength(0);
    expect(screen.getByRole('heading', { level: 2, name: 'Search results' })).toBeInTheDocument();
  });

  test('Escape clears the field and closes the results; the page is back', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/recording?q=audio';
    renderSettings();
    await results();
    field().focus();
    await user.keyboard('{Escape}');
    expect(field()).toHaveValue('');
    expect(screen.queryByRole('list', { name: 'Settings found' })).not.toBeInTheDocument();
    expect(await screen.findByRole('form', { name: 'Recording' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/settings/recording');
  });

  test("a camera's open panel keeps its unsaved edit through a search", async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/cameras';
    renderSettings(undefined, undefined, 'days');
    const table = await screen.findByRole('table', { name: 'Cameras' });
    await user.click(await within(table).findByRole('button', { name: 'Gate' }));
    const panel = await screen.findByRole('complementary', { name: 'Gate' });
    await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
    const form = await within(panel).findByRole('form', { name: 'Gate settings' });
    const days = within(form).getByRole('spinbutton', { name: 'Talk volume' });
    await user.clear(days);
    await user.type(days, '7');

    await user.type(field(), 'audio');
    await results();
    expect(screen.queryByRole('complementary', { name: 'Gate' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');

    expect(
      within(await screen.findByRole('complementary', { name: 'Gate' })).getByRole('spinbutton', {
        name: 'Talk volume',
      }),
    ).toHaveValue(7);
  });

  test('a link in the menu leaves the search for its page', async () => {
    window.location.hash = '#/settings?q=audio';
    renderSettings();
    await results();
    go('#/settings/system');
    expect(field()).toHaveValue('');
    expect(screen.getByRole('heading', { level: 2, name: 'System' })).toBeInTheDocument();
  });
});

describe('the results', () => {
  test('"disk too low" shows the Space card first, the slow-disk row lit and its words marked', async () => {
    window.location.hash = '#/settings?q=disk%20too%20low';
    renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    expect(within(first).getAllByRole('link')[0]).toHaveTextContent(
      'Storage & Retention › Storage › Space',
    );
    // The whole card, with its live controls.
    expect(
      within(first).getByRole('radiogroup', { name: 'When the disk is too slow' }),
    ).toBeVisible();
    expect(
      within(first).getByRole('spinbutton', { name: 'Warn about locked clips at' }),
    ).toBeVisible();
    const lit = first.querySelectorAll('[data-search-hit]');
    expect(Array.from(lit, (row) => row.getAttribute('data-setting-path'))).toEqual([
      'storage.slow_disk_priority',
    ]);
    expect(Array.from(lit[0]?.querySelectorAll('mark') ?? [], (mark) => mark.textContent)).toEqual([
      'disk',
      'slow',
    ]);
  });

  test('the count is announced and the list is named', async () => {
    window.location.hash = '#/settings?q=disk%20too%20low';
    renderSettings();
    const count = (await cards()).length;
    await waitFor(() => {
      expect(statuses()).toContain(
        `${count} ${count === 1 ? 'section matches' : 'sections match'} “disk too low”.`,
      );
    });
  });

  test('several matches in one card are one card', async () => {
    window.location.hash = '#/settings?q=stream%20silence';
    renderSettings();
    const advanced = (await cards()).filter((card) =>
      within(card).queryByText('Recording › Advanced'),
    );
    expect(advanced).toHaveLength(1);
    expect(advanced[0]?.querySelectorAll('[data-search-hit]')).toHaveLength(2);
  });

  test('an Advanced card is shown open', async () => {
    window.location.hash = '#/settings?q=write%20queue';
    renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    expect(within(first).getByRole('button', { name: 'Advanced' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
    expect(within(first).getByRole('radiogroup', { name: 'Write queue memory' })).toBeVisible();
  });

  test('an Advanced card in the results can be closed', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=write%20queue';
    renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    const toggle = within(first).getByRole('button', { name: 'Advanced' });
    await user.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
  });

  test('a card found by its value stays while the value is edited, and keeps the focus', async () => {
    const user = userEvent.setup();
    // The event log keeps 90 days by default: a value found in its row.
    window.location.hash = '#/settings?q=90';
    renderSettings();
    const logs = (await cards()).find((card) => within(card).queryByText('System › Logs'));
    if (!logs) throw new Error('no card');
    const days = within(logs).getByRole('spinbutton', { name: 'Keep events for' });
    await user.clear(days);
    await user.type(days, '7');
    expect(days).toBeInTheDocument();
    expect(days).toHaveFocus();
    expect(days).toHaveValue(7);
  });

  test('the settings search finds a camera by name', async () => {
    const user = userEvent.setup();
    renderSettings();
    await user.type(field(), 'yard');
    await waitFor(() => {
      expect(statuses()).toContain('1 camera matches “yard”.');
    });
    await user.clear(field());
    await user.type(field(), 'gat');
    const others = await screen.findByRole('list', { name: 'Other settings found' });
    const link = within(others).getByRole('link', { name: 'Cameras › Gate' });
    expect(link).toHaveAttribute('href', '#/settings/cameras/gate');

    await user.click(link);
    expect(await screen.findByRole('complementary', { name: 'Gate' })).toBeVisible();
    expect(window.location.hash).toBe('#/settings/cameras/gate');
    expect(field()).toHaveValue('');

    // From that camera's own page, choosing it again closes the search too.
    await user.type(field(), 'gate');
    await user.click(
      within(await screen.findByRole('list', { name: 'Other settings found' })).getByRole('link', {
        name: 'Cameras › Gate',
      }),
    );
    expect(field()).toHaveValue('');
    expect(screen.getByRole('complementary', { name: 'Gate' })).toBeVisible();
  });

  test('a value-only search result stays after Save', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=90';
    const { calls } = renderSettings();
    const patches = () => calls.filter((call) => call.startsWith('PATCH api/v1/settings')).length;
    const totalDays = async () =>
      within(await results()).getByRole('spinbutton', { name: 'Keep events for' });
    const setTotalDays = async (days: number) => {
      const saved = patches();
      await user.clear(await totalDays());
      await user.type(await totalDays(), String(days));
      await user.click(screen.getByRole('button', { name: 'Save' }));
      await waitFor(() => {
        expect(patches()).toBe(saved + 1);
      });
    };
    // A value no other row holds, so only the value finds the card.
    await setTotalDays(47);
    await user.clear(field());
    await user.type(field(), '47');
    const place = 'System › Logs';
    const shown = async () =>
      (await cards()).map((card) => card.querySelector('[data-search-result]')?.textContent);
    await waitFor(async () => {
      expect(await shown()).toEqual([place]);
    });

    await setTotalDays(8);

    expect(await shown()).toEqual([place]);
    expect(await totalDays()).toHaveValue(8);
  });

  test('Escape in an open (i) tip of a result closes the tip, not the search', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=locked';
    renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    const tip = within(first).getByRole('button', {
      name: 'More about Warn about locked clips at',
    });
    tip.focus();
    await user.keyboard('{Escape}');
    expect(field()).toHaveValue('locked');
    expect(screen.getByRole('list', { name: 'Settings found' })).toBeInTheDocument();
    // A second Escape, the tip being closed, closes the search.
    await user.keyboard('{Escape}');
    expect(field()).toHaveValue('');
  });

  test('a single letter asks for more instead of saying nothing matches', async () => {
    window.location.hash = '#/settings?q=r';
    renderSettings();
    expect(await screen.findByText('Keep typing to search the settings.')).toBeInTheDocument();
    expect(screen.queryByText(/No settings match/)).not.toBeInTheDocument();
  });

  test('the count is announced once typing pauses, not at every key', async () => {
    const user = userEvent.setup();
    renderSettings();
    await screen.findByRole('form', { name: 'General' });
    await user.type(field(), 'retention');
    const said = statuses().filter((text) => /match/.test(text));
    expect(said).toEqual([]);
    await waitFor(() => {
      expect(statuses().some((text) => /match(es)? “retention”./.test(text))).toBe(true);
    });
  });

  test('a query typed with the Russian layout on is searched as the Latin keys', async () => {
    window.location.hash = `#/settings?q=${encodeURIComponent('вшыл')}`;
    renderSettings();
    const [first] = await cards();
    expect(within(first ?? document.body).getAllByRole('link')[0]).toHaveTextContent(
      'Storage & Retention › Storage › Space',
    );
    expect(screen.getByText(/Showing results for:/)).toHaveTextContent('Showing results for: disk');
  });

  test('nothing found says so, suggests other words, and a suggestion searches it', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=xylophone';
    renderSettings();
    expect(await screen.findByText('No settings match “xylophone”')).toBeInTheDocument();
    await waitFor(() => {
      expect(statuses()).toContain('No settings match “xylophone”.');
    });
    await user.click(screen.getByRole('button', { name: 'audio' }));
    expect(field()).toHaveValue('audio');
    expect(await cards()).not.toHaveLength(0);
  });

  test('a control in the results saves as on its page, through the same save bar', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=disk%20too%20low';
    const { calls } = renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    await user.click(within(first).getByRole('radio', { name: 'Equal' }));
    expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(calls).toContain(
        'PATCH api/v1/settings {"values":{"storage.slow_disk_priority":"equal"},"revision":1}',
      );
    });
    expect(within(first).getByRole('radio', { name: 'Equal' })).toBeChecked();
  });

  test('the stored-settings warning shows once over the results, not in each card', async () => {
    window.location.hash = '#/settings?q=disk';
    renderSettings(undefined, undefined, undefined, true);
    const found = await cards();
    expect(found.length).toBeGreaterThan(1);

    const warnings = screen.getAllByText(/Some stored settings cannot be read/);
    expect(warnings).toHaveLength(1);
    expect(await results()).not.toContainElement(warnings[0] ?? null);
  });

  test('a page still warns that stored settings cannot be read', async () => {
    window.location.hash = '#/settings/general';
    renderSettings(undefined, undefined, undefined, true);
    expect(await screen.findByText(/Some stored settings cannot be read/)).toBeInTheDocument();
  });

  test('a value the server refuses is shown at its field in the results, which takes the focus', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=locked%20clips';
    renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    const percent = within(first).getByRole('spinbutton', { name: 'Warn about locked clips at' });
    await user.clear(percent);
    await user.type(percent, '500');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(percent).toHaveFocus();
    });
    expect(percent).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByText('Refused on another page:')).not.toBeInTheDocument();
  });
});

describe('moving through the results', () => {
  test('arrows move between the cards and back to the field', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=stream';
    renderSettings();
    const links = within(await results())
      .getAllByRole('link')
      .filter((link) => link.hasAttribute('data-search-result'));
    expect(links.length).toBeGreaterThan(1);
    field().focus();
    await user.keyboard('{ArrowDown}');
    expect(links[0]).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    expect(links[1]).toHaveFocus();
    await user.keyboard('{ArrowUp}{ArrowUp}');
    expect(field()).toHaveFocus();
  });

  test('Enter on a card goes to its page and focuses the row found', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=disk%20too%20low';
    renderSettings();
    await results();
    field().focus();
    await user.keyboard('{ArrowDown}{Enter}');
    expect(window.location.hash).toBe('#/settings/storage/storage');
    await screen.findByRole('form', { name: 'Storage' });
    await waitFor(() => {
      expect(screen.getByRole('radio', { name: 'Protect low quality' })).toHaveFocus();
    });
    expect(field()).toHaveValue('');
  });

  test('a result on the page the search began on, chosen by keyboard, closes the search and focuses its row', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/recording';
    renderSettings();
    await screen.findByRole('form', { name: 'Recording' });
    await user.type(field(), 'segment length');
    await results();
    await user.keyboard('{ArrowDown}{Enter}');
    expect(window.location.hash).toBe('#/settings/recording');
    await waitFor(() => {
      expect(screen.getByRole('spinbutton', { name: 'Segment length' })).toHaveFocus();
    });
    expect(field()).toHaveValue('');
    expect(screen.queryByRole('list', { name: 'Settings found' })).not.toBeInTheDocument();
  });

  test('a result on the page the search began on, clicked, closes the search and focuses its row', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/storage/storage';
    renderSettings();
    await screen.findByRole('form', { name: 'Storage' });
    await user.type(field(), 'locked clips');
    await user.click(
      within(await results()).getByRole('link', { name: 'Storage & Retention › Storage › Space' }),
    );
    expect(window.location.hash).toBe('#/settings/storage/storage');
    await waitFor(() => {
      expect(screen.getByRole('spinbutton', { name: 'Warn about locked clips at' })).toHaveFocus();
    });
    expect(field()).toHaveValue('');
  });

  test('Enter in the field goes to the first card', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=segment%20length';
    renderSettings();
    await results();
    field().focus();
    await user.keyboard('{Enter}');
    expect(window.location.hash).toBe('#/settings/recording');
    await waitFor(() => {
      expect(screen.getByRole('spinbutton', { name: 'Segment length' })).toHaveFocus();
    });
  });

  test('a jump into a closed Advanced section opens it', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=main%20stream%20silence';
    renderSettings();
    await results();
    field().focus();
    await user.keyboard('{Enter}');
    await waitFor(() => {
      expect(screen.getByRole('spinbutton', { name: 'Main stream silence' })).toHaveFocus();
    });
    expect(screen.getByRole('button', { name: 'Advanced' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
  });

  test('a jump to a PTZ axis switch opens the PTZ card’s Advanced group', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=invert%20up%20and%20down';
    renderSettings();
    const [first] = await cards();
    if (!first) throw new Error('no card');
    // In the results the group is open, so the row found is in sight.
    expect(within(first).getByRole('switch', { name: 'Invert up and down' })).toBeVisible();
    field().focus();
    await user.keyboard('{Enter}');
    expect(window.location.hash).toBe('#/settings/cameras');
    await waitFor(() => {
      expect(screen.getByRole('switch', { name: 'Invert up and down' })).toHaveFocus();
    });
    const card = screen.getByRole('region', { name: 'PTZ' });
    expect(within(card).getByRole('button', { name: 'Advanced' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
  });

  test('a jump to the space limit set as a size focuses its row as it is drawn', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=space%20limit';
    renderSettings({ 'storage.space_limit_bytes': 500e9 });
    await results();
    field().focus();
    await user.keyboard('{Enter}');
    await waitFor(() => {
      expect(
        document.querySelector('[data-setting-path="storage.space_limit_bytes"]'),
      ).toContainElement(document.activeElement as HTMLElement);
    });
  });

  test('a jump to a row its choice hides focuses that choice, and nothing is left to jump later', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings?q=ntp%20server';
    renderSettings();
    await results();
    field().focus();
    await user.keyboard('{Enter}');
    const sync = await screen.findByRole('radiogroup', { name: 'Keep cameras on time' });
    const checked = within(sync).getByRole('radio', { name: 'Sync from the server' });
    await waitFor(() => {
      expect(checked).toHaveFocus();
    });
    // Revealing the row later does not take the focus to it.
    const ntp = within(sync).getByRole('radio', { name: 'Use NTP server' });
    await user.click(ntp);
    expect(await screen.findByRole('textbox', { name: 'NTP server' })).toBeVisible();
    expect(ntp).toHaveFocus();
  });
});

describe('the index covers every row', () => {
  /** Every page of the settings, from the menu and the tabs the screen draws. */
  const PAGES = SECTIONS.flatMap((section) =>
    section.id === 'storage'
      ? STORAGE_TABS.map((tab) => `#/settings/storage/${tab.value}`)
      : section.id === 'intelligence'
        ? // Its core tabs; a module's tab draws nothing yet.
          ['detection', 'budget', 'models'].map((tab) => `#/settings/intelligence/${tab}`)
        : [`#/settings/${section.id}`],
  );
  /** The pages the index has cards on; the others must draw no setting rows. */
  // Settings › Modules has a card per module (built from `GET modules`), not one of the catalogue.
  const INDEXED = new Set([
    ...Object.values(SEARCH_CARDS).map((card) => card.href),
    '#/settings/modules',
  ]);

  const same = (a: string, b: string) => words(a).join(' ') === words(b).join(' ');
  const description = (path: string) =>
    MOCK_SETTINGS.find((setting) => setting.path === path)?.description;
  /** The entry a drawn row belongs to: by its key, or a setting it shows another way. */
  const entryOf = (key: string): CatalogEntry | undefined =>
    [...CATALOG, ...MODULE_DRAWN].find(
      (candidate) => entryHolds(candidate, key) || candidate.alsoPaths?.includes(key),
    );

  /** Every setting row of every page, with Advanced opened. */
  /** Whether a walk drew Background analysis, which only an administrator's walk can. */
  let budgetWalked = false;

  async function renderedRows(): Promise<HTMLElement[]> {
    const user = userEvent.setup();
    const rows: HTMLElement[] = [];
    for (const listed of PAGES) {
      // Settings › Modules draws its rows in a module's panel: the box of these tests has plates.
      const page = listed === '#/settings/modules' ? '#/settings/modules/plates' : listed;
      go(page);
      if (INDEXED.has(listed)) {
        // A page whose every row is in its closed Advanced card (API) is drawn once that card is.
        await waitFor(() => {
          expect(
            document.querySelector('[data-setting-row]') ??
              screen.queryByRole('button', { name: 'Advanced' }),
          ).not.toBeNull();
        });
      } else {
        await screen.findByRole('heading', { level: 2 });
      }
      // Background analysis is an administrator's, with a module beyond detection on; without
      // that its address shows Detection, walked already. Drawn, it has no setting row since its
      // budget went, so it is checked for none below.
      if (listed === '#/settings/intelligence/budget') {
        const selected = await screen.findAllByRole('tab', { selected: true });
        if (!selected.some((tab) => tab.textContent === 'Background analysis')) continue;
        budgetWalked = true;
      }
      // Advanced, and the retention's Space split, opened.
      for (const button of screen.queryAllByRole('button', {
        name: /^(Advanced|Space split)$/,
        expanded: false,
      })) {
        await user.click(button);
      }
      const drawn = Array.from(document.querySelectorAll<HTMLElement>('[data-setting-row]'));
      if (!INDEXED.has(listed)) {
        expect(drawn, `${page} draws setting rows the search does not know`).toEqual([]);
      }
      rows.push(...drawn);
    }
    return rows;
  }

  /** Every option of a select, read by opening its list and closing it again. */
  function optionsOf(box: Element): string[] {
    fireEvent.click(box);
    const list = document.getElementById(box.getAttribute('aria-controls') ?? '');
    const texts = Array.from(list?.querySelectorAll('[role="option"]') ?? [], (option) =>
      option.textContent.trim(),
    );
    fireEvent.click(box);
    return texts;
  }

  function check(row: HTMLElement, seen: Set<string>) {
    const key = row.getAttribute('data-setting-row') ?? '';
    const entry = entryOf(key);
    expect(entry, `the row ${key} has no entry in the search index`).toBeDefined();
    if (!entry) return;
    seen.add(entry.key);
    const [labelColumn, controlColumn] = Array.from(row.children);
    const label = labelColumn?.querySelector('[id$="-label"]')?.textContent ?? '';
    // A family's row is labelled by its own kind: the index labels it the same (`buildIndex`).
    const familyLabel = entry.family ? kindLabel(key.split('.').slice(3).join('.')) : null;
    expect(
      (familyLabel === null ? [entry.label, ...(entry.revealed ?? [])] : [familyLabel]).some(
        (known) => same(known, label),
      ),
      `the row "${label}" (${key}) is indexed as "${entry.label}"`,
    ).toBe(true);
    if (same(label, entry.label)) {
      // The (i) the row shows is the entry's help, or else the server's description of it.
      // A live line of the (i) (`data-live`, such as the event log's days) says a value as set now: it is not indexed.
      const tipElement = labelColumn?.querySelector('[role="tooltip"]') ?? null;
      const tip =
        tipElement === null
          ? null
          : Array.from(tipElement.childNodes)
              .filter((node) => !(node instanceof HTMLElement && node.hasAttribute('data-live')))
              .map((node) => node.textContent)
              .join(' ');
      const expected = entry.help ?? description(key);
      if (tip !== null) {
        expect(expected, `the (i) of "${label}" has no help text in the index`).toBeDefined();
        expect(same(tip, expected ?? ''), `the (i) of "${label}" differs from the index`).toBe(
          true,
        );
      } else {
        expect(entry.help, `"${label}" has help in the index but no (i)`).toBeUndefined();
      }
    }
    const choices = [
      ...Array.from(controlColumn?.querySelectorAll('label') ?? [])
        .filter((choice) => choice.querySelector('input[type="radio"], input[type="checkbox"]'))
        .map((choice) => choice.textContent),
      ...Array.from(controlColumn?.querySelectorAll('[role="combobox"]') ?? []).flatMap(optionsOf),
    ].filter((text) => text.trim() !== '');
    // Choices read from the box (the AI host's models) cannot be in the index.
    if (entry.optionsFromBox) return;
    for (const choice of choices) {
      expect(
        (entry.options ?? []).some((known) => same(known, choice)),
        `the choice "${choice}" of "${label}" is not in the index`,
      ).toBe(true);
    }
  }

  test('face recognition is not offered while the box has no faces module that is on', async () => {
    // The core index names no face setting: the module brings its own rows.
    expect(CATALOG.find((entry) => entry.key === 'analysis.face_recognition')).toBeUndefined();
    window.location.hash = '#/settings?q=face recognition';
    renderSettings();
    const found = await results();
    expect(within(found).queryByRole('checkbox', { name: 'Face recognition' })).toBeNull();
  });

  test('every setting a page edits has an entry, whether its row is drawn now or not', () => {
    const missing = Object.values(SECTION_PATHS)
      .flat()
      .filter((path) => !entryOf(path));
    expect(missing).toEqual([]);
  });

  test('each rendered row has an entry with its label, (i) text and choices, both before and after a choice reveals more', async () => {
    const seen = new Set<string>();
    renderSettings();
    for (const row of await renderedRows()) check(row, seen);
    // Rows a choice reveals, as an administrator: the plates module on offers Background analysis.
    document.body.innerHTML = '';
    renderSettings(
      REVEALING,
      <AsAdmin>
        <Routed />
      </AsAdmin>,
    );
    for (const row of await renderedRows()) check(row, seen);
    expect(budgetWalked).toBe(true);
    // The fixed days are drawn under their own strategy only.
    document.body.innerHTML = '';
    renderSettings(REVEALING, undefined, 'days');
    for (const row of await renderedRows()) check(row, seen);
    // The event days, which the days mode reveals in place of the share.
    document.body.innerHTML = '';
    renderSettings(REVEALING_DAYS);
    for (const row of await renderedRows()) check(row, seen);
    // And nothing in the index that no page draws.
    expect(DRAWN.map((entry) => entry.key).filter((key) => !seen.has(key))).toEqual([]);
  }, 60_000);

  /** One card alone, as the results draw it, on the global layer. */
  function CardAlone({ id }: { id: CardId }) {
    const api = useApi();
    const scope = useSettingsScope({
      layer: 'global',
      load: () => api.getSettings(),
      update: (request) => api.updateSettings(request),
      ownPaths: Object.values(SECTION_PATHS).flat(),
      inheritedValue: settingDefault,
    });
    if (scope.settings === null) return null;
    return (
      <div data-scope="global">
        <CardView id={id} scope={scope} health={null} />
      </div>
    );
  }

  test.each(CARD_IDS)('the card %s draws exactly the rows the index files under it', async (id) => {
    // The automatic retention and the fixed days are drawn under their own strategies.
    const drawn = new Set<string>();
    for (const [strategy, values] of [
      ['space', REVEALING],
      ['days', REVEALING],
      ['space', REVEALING_DAYS],
    ] as const) {
      document.body.innerHTML = '';
      renderSettings(values, <CardAlone id={id} />, strategy);
      await waitFor(() => {
        expect(document.querySelector('[data-setting-row]')).not.toBeNull();
      });
      for (const button of screen.queryAllByRole('button', {
        name: 'Space split',
        expanded: false,
      })) {
        fireEvent.click(button);
      }
      for (const row of document.querySelectorAll('[data-setting-row]')) {
        const key = row.getAttribute('data-setting-row') ?? '';
        drawn.add(entryOf(key)?.key ?? key);
      }
    }
    const filed = new Set(DRAWN.filter((entry) => entry.card === id).map((entry) => entry.key));
    expect(drawn).toEqual(filed);
  });

  test.each(DRAWN.map((entry) => [entry.label, entry] as const))(
    'searching "%s" shows its card with its row lit',
    async (label, entry) => {
      window.location.hash = `#/settings?q=${encodeURIComponent(label)}`;
      renderSettings(REVEALING);
      const [first] = await cards();
      if (!first) throw new Error('no card');
      expect(within(first).getAllByRole('link')[0]).toHaveTextContent(
        cardPlace(searchCardOf(entry.card, [PLATES_ON])),
      );
      // A card that reads its own values first (the delivery settings) lights its row once drawn.
      await waitFor(() => {
        const lit = Array.from(first.querySelectorAll('[data-search-hit]'), (row) =>
          row.getAttribute('data-setting-row'),
        );
        // The space limit's row is filed under the setting it shows: the share, or the fixed size.
        expect(
          lit.some((key) => entryHolds(entry, key ?? '') || entry.alsoPaths?.includes(key ?? '')),
        ).toBe(true);
      });
    },
  );
});
