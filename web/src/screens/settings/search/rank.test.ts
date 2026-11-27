import { describe, expect, test } from 'vitest';
import { MOCK_SETTINGS } from '../../../api/mockSettings';
import type { SettingValue } from '../../../api/types';
import type { SettingsScope } from '../useSettingsScope';
import { buildIndex, type CardId } from './catalog';
import { parseQuery, words } from './match';
import { rankCards, scoreRow, type Field, type IndexedRow } from './rank';

/** The global settings as the mock's server lists them, every value at its default. */
function defaults(): SettingsScope {
  const values = new Map<string, SettingValue>(
    MOCK_SETTINGS.filter((setting) => setting.levels.includes('global')).map((setting) => [
      setting.path,
      {
        path: setting.path,
        value: setting.fallback,
        source: 'default',
        unit: setting.unit,
        description: setting.description,
      },
    ]),
  );
  return {
    settings: { values: Array.from(values.values()), revision: 'r1', unreadable: false },
    draft: {},
    stored: (path: string) => values.get(path),
  } as unknown as SettingsScope;
}

const index = buildIndex(defaults(), { themeLabel: 'System' });
const find = (text: string) => rankCards(index, parseQuery(text));

/** A made-up row with words in only some fields. */
function row(key: string, card: string, fields: Partial<Record<Field, string>>): IndexedRow {
  const all: Field[] = ['label', 'option', 'value', 'title', 'help', 'keyword', 'place'];
  return {
    key,
    card,
    fields: Object.fromEntries(all.map((field) => [field, words(fields[field] ?? '')])) as Record<
      Field,
      string[]
    >,
  };
}

describe("the owner's example", () => {
  test('"disk too low" puts the Space card first, with "When the disk is too slow" lit', () => {
    const [first] = find('disk too low');
    expect(first?.card).toBe<CardId>('storage.space');
    expect(first?.rows[0]).toBe('storage.slow_disk_priority');
    // Only the rows that matched every word are lit: not the space limit, which is only "disk".
    expect(first?.rows).not.toContain('storage.space_limit_percent');
  });

  test('the slow-disk words of the owner find the same row', () => {
    for (const text of ['slow disk', 'write speed', 'drops', 'disk too slow']) {
      expect(find(text)[0]?.rows[0], text).toBe('storage.slow_disk_priority');
    }
  });
});

describe('realistic searches and typos', () => {
  test.each<[string, CardId, string]>([
    ['retension', 'retention.kept', 'retention.total_days'],
    ['how long are recordings kept', 'retention.kept', 'retention.total_days'],
    // Talk has a row named Microphone (the browser's input); recording sound is found by "audio".
    ['micropone', 'general.talk', 'label:Microphone'],
    ['audoi', 'recording.main', 'recording.audio'],
    ['dark mode', 'general.theme', 'label:Theme'],
    ['jurisdiciton', 'general.privacy', 'privacy.jurisdiction'],
    ['locked clips', 'storage.space', 'storage.locked_share_warning_percent'],
    ['lock', 'storage.space', 'storage.locked_share_warning_percent'],
    ['stream silence', 'recording.advanced', 'streams.main.silence_timeout'],
    ['ram', 'storage.advanced', 'storage.write_queue_budget_bytes'],
    ['pre rol', 'recording.main', 'events.pre_roll'],
    ['motion sensitivity', 'intelligence.detection', 'detection.motion_sensitivity'],
    ['motion event sensitivity', 'events.types', 'detection.motion_event_sensitivity'],
    ['longest event', 'recording.main', 'events.max_duration'],
  ])('"%s" finds %s first, at %s', (text, card, key) => {
    const [first] = find(text);
    expect(first?.card).toBe(card);
    expect(first?.rows).toContain(key);
  });

  test.each<[string, CardId[]]>([
    ['disk too low', ['storage.space']],
    ['theme', ['general.theme']],
    ['them', ['general.theme']],
    ['dark', ['general.theme']],
    ['lock', ['storage.space']],
    ['user', ['notifications.mail']],
    ['account', ['notifications.mail']],
    ['weather forecast', []],
    ['ssd', ['storage.space']],
    ['quality split', ['retention.kept']],
    ['cameras get', ['retention.kept']],
    // The wanted camera settings replaced the automatic AAC switch.
    ['aac', ['cameras.wanted']],
    ['codec', ['cameras.wanted']],
    ['h.265', ['cameras.wanted']],
    ['the same history', ['retention.kept']],
    ['hard drive', ['storage.space']],
    ['tb', ['storage.space']],
    ['preroll', ['recording.main']],
    ['pre-roll', ['recording.main']],
  ])('"%s" brings only %j', (text, expected) => {
    expect(find(text).map((hit) => hit.card)).toEqual(expected);
  });

  test.each<[string, CardId]>([
    ['kept', 'retention.kept'],
    ['keep', 'retention.kept'],
    ['storage full', 'storage.space'],
    ['disc', 'storage.space'],
    ['hdd', 'storage.space'],
  ])('"%s" ranks %s first', (text, card) => {
    expect(find(text)[0]?.card).toBe(card);
  });

  test('a word being typed already finds what it starts', () => {
    expect(find('reten')[0]?.card).toBe<CardId>('retention.kept');
  });

  test('nothing is found for words no setting has, or for small words alone', () => {
    expect(find('xylophone')).toEqual([]);
    expect(find('is a')).toEqual([]);
    expect(find('is the ')).toEqual([]);
  });

  test('the current value is searched too', () => {
    // The slow-disk priority's default is one of its options; "System" is the theme's. The System page's own
    // cards (Updates, five rows) come too, by the page's name.
    expect(find('system').map((hit) => hit.card)).toContain<CardId>('general.theme');
  });

  test('the section names are searched: "storage" brings the storage cards', () => {
    const cards = find('storage').map((hit) => hit.card);
    expect(cards).toEqual(expect.arrayContaining(['storage.space', 'storage.advanced']));
  });

  test('at most 8 cards come back', () => {
    expect(rankCards(index, parseQuery('s'), 8).length).toBeLessThanOrEqual(8);
    expect(find('the days stream disk faces theme log quality event').length).toBeLessThanOrEqual(
      8,
    );
  });
});

describe('ranking', () => {
  const query = parseQuery('quota');

  test('a label beats an option, an option beats help, help beats a keyword', () => {
    const label = scoreRow(row('a', 'x', { label: 'Quota' }), query).score;
    const option = scoreRow(row('b', 'x', { option: 'Quota' }), query).score;
    const help = scoreRow(row('c', 'x', { help: 'The quota of the disk.' }), query).score;
    const keyword = scoreRow(row('d', 'x', { keyword: 'quota' }), query).score;
    expect(label).toBeGreaterThan(option);
    expect(option).toBeGreaterThan(help);
    expect(help).toBeGreaterThan(keyword);
    expect(keyword).toBeGreaterThan(0);
  });

  test('more words matched rank higher, even in weaker fields', () => {
    const two = parseQuery('disk quota');
    const both = scoreRow(row('a', 'x', { keyword: 'disk quota' }), two).score;
    const one = scoreRow(row('b', 'x', { label: 'Disk' }), two).score;
    expect(both).toBeGreaterThan(one);
  });

  test('an exact match beats a slip in the same field', () => {
    const exact = scoreRow(row('a', 'x', { label: 'Slow' }), parseQuery('slow')).score;
    const slip = scoreRow(row('b', 'x', { label: 'Slow' }), parseQuery('slwo')).score;
    expect(exact).toBeGreaterThan(slip);
  });

  test('a card is as good as its best row: weak hits in one card do not beat a strong one', () => {
    const rows = [
      row('weak-1', 'many', { help: 'disk' }),
      row('weak-2', 'many', { help: 'disk' }),
      row('weak-3', 'many', { help: 'disk' }),
      row('strong', 'one', { label: 'Disk' }),
    ];
    expect(rankCards(rows, parseQuery('disk')).map((hit) => hit.card)).toEqual(['one', 'many']);
  });

  test('only the cards that match as many words as the best one are kept', () => {
    const rows = [
      row('both', 'one', { label: 'Disk speed' }),
      row('disk', 'two', { label: 'Disk' }),
      row('speed', 'three', { label: 'Speed' }),
    ];
    expect(rankCards(rows, parseQuery('disk speed')).map((hit) => hit.card)).toEqual(['one']);
  });

  test('a slip counts nowhere when the word itself is found somewhere', () => {
    const rows = [row('a', 'one', { label: 'Dark' }), row('b', 'two', { help: 'is marked' })];
    expect(rankCards(rows, parseQuery('dark')).map((hit) => hit.card)).toEqual(['one']);
    // Alone, the slip is still found.
    expect(rankCards([row('b', 'two', { label: 'Slow' })], parseQuery('slwo'))).toHaveLength(1);
  });

  test('two words side by side in one text beat the same words apart', () => {
    const rows = [
      row('apart', 'one', { help: 'full quality', place: 'Storage' }),
      row('together', 'two', { keyword: 'storage full' }),
    ];
    expect(rankCards(rows, parseQuery('storage full'))[0]?.card).toBe('two');
  });

  test('several matches in one card are one card', () => {
    const rows = [row('a', 'card', { label: 'Disk' }), row('b', 'card', { option: 'Disk' })];
    const hits = rankCards(rows, parseQuery('disk'));
    expect(hits).toHaveLength(1);
    expect(hits[0]?.rows).toEqual(['a', 'b']);
  });

  test('a label typed whole beats a card of rows that only have its words, also while its last small word is typed', () => {
    // The age limit's tip says "keeps" and "event": one more row of the retention card with both
    // words tied that card with "Keep events for" in System, Logs, and the earlier card won.
    const rows = [
      row('days', 'retention', { label: 'Keep event footage longer' }),
      row('hq', 'retention', { label: 'High quality event days', help: 'kept' }),
      row('lq', 'retention', { label: 'Low quality event days', help: 'kept' }),
      row('quality', 'retention', { label: 'Event quality', option: 'Keep both' }),
      row('cap', 'retention', { label: 'Age limit', option: 'Never keep footage', help: 'event' }),
      row('more', 'retention', { label: 'Event footage', help: 'keeps it' }),
      row('logs', 'logs', { label: 'Keep events for' }),
    ];
    for (const typed of ['Keep events for', 'Keep events for ', 'keep events']) {
      expect(rankCards(rows, parseQuery(typed))[0]?.card).toBe('logs');
    }
  });

  test('a small word being typed after the label is no whole label of it', () => {
    const logs = row('logs', 'logs', { label: 'Keep events for' });
    expect(scoreRow(logs, parseQuery('Keep events the')).score).toBeLessThan(
      scoreRow(logs, parseQuery('Keep events for')).score,
    );
  });
});

test('the real index: "Keep events for" finds System, Logs first', () => {
  expect(find('Keep events for')[0]?.card).toBe('system.logs');
  expect(find('Keep events for')[0]?.rows).toContain('logs.event_days');
});
