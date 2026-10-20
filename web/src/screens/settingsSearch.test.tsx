import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, describe, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { SettingData, Settings as SettingsAnswer } from '../api/types';
import { applyThemeChoice } from '../theme';
import { Settings } from './Settings';
import { CATALOG, SEARCH_CARDS, cardPlace, type CatalogEntry } from './settings/search/catalog';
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
 * high-quality days, the event days, the write queue size, the space limit size, the days unknown
 * faces are kept, and the kinds of a counted source.
 */
const REVEALING: Readonly<Record<string, SettingData>> = {
  'recording.mode': 'events_only',
  'retention.tiered': true,
  'retention.event_days': 10,
  'storage.write_queue_budget_bytes': 128 * 1024 * 1024,
  'storage.space_limit_bytes': 500e9,
  'analysis.unknown_face_days': 30,
  'events.counted': [{ source: 'onvif_profile_m' }],
};

function renderSettings(values?: Readonly<Record<string, SettingData>>) {
  const box = createMockControlPlane();
  const calls: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    calls.push(`${method} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim());
    const answer = await box.fetch(input, init);
    if (!values || method !== 'GET' || input.replace(/^api\/v1\//, '') !== 'settings') {
      return answer;
    }
    const settings = (await answer.json()) as SettingsAnswer;
    return json({
      ...settings,
      values: settings.values.map((value) =>
        value.path in values ? { ...value, value: values[value.path], source: 'global' } : value,
      ),
    });
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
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
    renderSettings();
    const table = await screen.findByRole('table', { name: 'Cameras' });
    await user.click(await within(table).findByRole('button', { name: 'Gate' }));
    const panel = await screen.findByRole('complementary', { name: 'Gate' });
    await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
    const form = await within(panel).findByRole('form', { name: 'Gate settings' });
    const days = within(form).getByRole('spinbutton', { name: 'Total days' });
    await user.clear(days);
    await user.type(days, '7');

    await user.type(field(), 'audio');
    await results();
    expect(screen.queryByRole('complementary', { name: 'Gate' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');

    expect(
      within(await screen.findByRole('complementary', { name: 'Gate' })).getByRole('spinbutton', {
        name: 'Total days',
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
      expect(statuses()).toContain(`${count} sections match “disk too low”.`);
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

  test('a jump to a row with no setting focuses its page title', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/recording?q=log%20level';
    renderSettings();
    await results();
    field().focus();
    await user.keyboard('{Enter}');
    expect(window.location.hash).toBe('#/settings/system');
    await waitFor(() => {
      expect(screen.getByRole('heading', { level: 2, name: 'System' })).toHaveFocus();
    });
  });
});

describe('the index covers every row', () => {
  const PAGES = [
    '#/settings/general',
    '#/settings/recording',
    '#/settings/storage/storage',
    '#/settings/storage/retention',
    '#/settings/system',
  ];

  const same = (a: string, b: string) => words(a).join(' ') === words(b).join(' ');

  /** Every setting row of every global page, with Advanced opened. */
  async function renderedRows(): Promise<HTMLElement[]> {
    const user = userEvent.setup();
    const rows: HTMLElement[] = [];
    for (const page of PAGES) {
      go(page);
      await waitFor(() => {
        expect(document.querySelector('[data-setting-row]')).not.toBeNull();
      });
      for (const button of screen.queryAllByRole('button', { name: 'Advanced', expanded: false })) {
        await user.click(button);
      }
      rows.push(...Array.from(document.querySelectorAll<HTMLElement>('[data-setting-row]')));
    }
    return rows;
  }

  function check(row: HTMLElement, seen: Set<string>) {
    const key = row.getAttribute('data-setting-row') ?? '';
    const entry: CatalogEntry | undefined = CATALOG.find(
      (candidate) => candidate.key === key || candidate.alsoPaths?.includes(key),
    );
    expect(entry, `the row ${key} has no entry in the search index`).toBeDefined();
    if (!entry) return;
    seen.add(entry.key);
    const [labelColumn, controlColumn] = Array.from(row.children);
    const label = labelColumn?.querySelector('[id$="-label"]')?.textContent ?? '';
    expect(
      [entry.label, ...(entry.revealed ?? [])].some((known) => same(known, label)),
      `the row "${label}" (${key}) is indexed as "${entry.label}"`,
    ).toBe(true);
    const tip = labelColumn?.querySelector('[role="tooltip"]')?.textContent ?? null;
    if (entry.help !== undefined && label === entry.label) {
      expect(same(tip ?? '', entry.help), `the (i) of "${label}" differs from the index`).toBe(
        true,
      );
    }
    const choices = [
      ...Array.from(controlColumn?.querySelectorAll('label') ?? [])
        .filter((choice) => choice.querySelector('input[type="radio"], input[type="checkbox"]'))
        .map((choice) => choice.textContent),
      ...Array.from(controlColumn?.querySelectorAll('option') ?? [], (option) => option.text),
    ].filter((text) => text.trim() !== '');
    for (const choice of choices) {
      expect(
        (entry.options ?? []).some((known) => same(known, choice)),
        `the choice "${choice}" of "${label}" is not in the index`,
      ).toBe(true);
    }
  }

  test('each rendered row has an entry with its label, (i) text and choices, both before and after a choice reveals more', async () => {
    const seen = new Set<string>();
    renderSettings();
    for (const row of await renderedRows()) check(row, seen);
    // Rows a choice reveals.
    document.body.innerHTML = '';
    renderSettings(REVEALING);
    for (const row of await renderedRows()) check(row, seen);
    // And nothing in the index that no page draws.
    expect(CATALOG.map((entry) => entry.key).filter((key) => !seen.has(key))).toEqual([]);
  }, 30_000);

  test.each(CATALOG.map((entry) => [entry.label, entry] as const))(
    'searching "%s" shows its card with its row lit',
    async (label, entry) => {
      window.location.hash = `#/settings?q=${encodeURIComponent(label)}`;
      renderSettings(REVEALING);
      const [first] = await cards();
      if (!first) throw new Error('no card');
      expect(within(first).getAllByRole('link')[0]).toHaveTextContent(
        cardPlace(SEARCH_CARDS[entry.card]),
      );
      const lit = Array.from(first.querySelectorAll('[data-search-hit]'), (row) =>
        row.getAttribute('data-setting-row'),
      );
      // The space limit's row is filed under the setting it shows: the share, or the fixed size.
      expect(lit.some((key) => key === entry.key || entry.alsoPaths?.includes(key ?? ''))).toBe(
        true,
      );
    },
  );
});
