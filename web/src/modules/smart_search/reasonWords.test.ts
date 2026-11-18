import { expect, test } from 'vitest';
import { english } from '../../i18n/generated/english';
import { isSmartSearchAnswer } from '../../api/shapes';
import { SMART_SEARCH_WORDS, type SmartSearchReason } from '../../api/types';
import { reasonWords } from './reasonWords';
import type { SmartSearchT } from './words';

const catalog = english.smart_search;

/** The catalog's text of a dotted key, its `{name}`s filled in. */
const t = ((key: string, values: Record<string, string> = {}) => {
  const text = key
    .split('.')
    .reduce<unknown>((at, part) => (at as Record<string, unknown>)[part], catalog) as string;
  return text.replace(/\{(\w+)\}/g, (_, name: string) => values[name] ?? '');
}) as unknown as SmartSearchT;

const possible: SmartSearchReason = {
  kind: 'describes',
  label: 'white car',
  score: 0.124,
  word: 'possible',
};

test('a ranked match under good says so, with its score', () => {
  expect(reasonWords(t, possible)).toBe('Matches your words, possible 0.12');
});

test('an answer may hold a possible match, and a filter still cannot ask for one', () => {
  const item = {
    kind: 'event',
    id: 'e1',
    cameraId: 'gate',
    from: '2026-11-18T07:00:00Z',
    to: '2026-11-18T07:00:20Z',
    score: 0.124,
    reasons: [possible],
  };

  expect(
    isSmartSearchAnswer({ items: [item], notSearched: [], textNotRead: null, chips: [] }),
  ).toBe(true);
  expect(SMART_SEARCH_WORDS).not.toContain('possible');
});
