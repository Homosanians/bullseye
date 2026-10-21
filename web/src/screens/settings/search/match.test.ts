import { describe, expect, test } from 'vitest';
import {
  allowedSlips,
  editDistance,
  fold,
  fromRussianLayout,
  markSegments,
  matchWord,
  parseQuery,
  QUALITY,
  stem,
  tokenize,
} from './match';

const word = (text: string, prefix = false) => ({ word: text, stem: stem(text), prefix });

describe('the tokenizer', () => {
  test('lower-cases, removes accents and splits on anything that is not a letter or digit', () => {
    expect(fold('Décor ÉTÉ')).toBe('decor ete');
    expect(tokenize('Pre-roll, 24/7 Café')).toEqual(['pre', 'roll', '24', '7', 'cafe']);
  });

  test('drops the small words that say nothing', () => {
    expect(tokenize('When the disk is too slow')).toEqual(['disk', 'slow']);
    expect(tokenize('disk too low')).toEqual(['disk', 'low']);
  });

  test('marks only the last word of a query as unfinished, and not after a space', () => {
    expect(parseQuery('disk lo').words.map((each) => each.prefix)).toEqual([false, true]);
    expect(parseQuery('disk lo ').words.map((each) => each.prefix)).toEqual([false, false]);
    expect(parseQuery('disk the').words.map((each) => each.startOnly ?? false)).toEqual([
      false,
      true,
    ]);
  });

  test('says when a query is nothing but small words', () => {
    expect(parseQuery('is the').onlyStopWords).toBe(true);
    expect(parseQuery('').onlyStopWords).toBe(false);
  });
});

describe('stemming', () => {
  test('lock, locks, locked and locking are one word', () => {
    expect(new Set(['lock', 'locks', 'locked', 'locking'].map(stem))).toEqual(new Set(['lock']));
  });

  test('plurals and past forms come back to the word', () => {
    expect(stem('days')).toBe('day');
    expect(stem('clips')).toBe('clip');
    expect(stem('boxes')).toBe('box');
    expect(stem('stopped')).toBe('stop');
    expect(stem('recording')).toBe('record');
    expect(stem('recorded')).toBe('record');
    expect(stem('policies')).toBe('policy');
    expect(stem('cases')).toBe('case');
    expect(stem('recordings')).toBe('record');
  });

  test('short words and words that only look plural stay as they are', () => {
    expect(stem('gb')).toBe('gb');
    expect(stem('less')).toBe('less');
    expect(stem('status')).toBe('status');
    expect(stem('analysis')).toBe('analysis');
    expect(stem('2048')).toBe('2048');
  });
});

describe('edit distance', () => {
  test('counts inserts, deletes, replacements and swapped neighbours as one slip each', () => {
    expect(editDistance('slow', 'slow')).toBe(0);
    expect(editDistance('low', 'slow')).toBe(1);
    expect(editDistance('disk', 'disc')).toBe(1);
    expect(editDistance('retnetion', 'retention')).toBe(1);
    expect(editDistance('audo', 'audio')).toBe(1);
    expect(editDistance('kitten', 'sitting')).toBe(3);
  });

  test('stops counting past the limit', () => {
    expect(editDistance('abcdef', 'uvwxyz', 1)).toBe(2);
    expect(editDistance('a', 'abcdef', 2)).toBe(3);
  });

  test('allows one slip from 4 letters and two from 8, on the longer word', () => {
    expect(allowedSlips('log', 'low')).toBe(0);
    expect(allowedSlips('low', 'slow')).toBe(1);
    expect(allowedSlips('retention', 'retentoin')).toBe(2);
  });
});

describe('matching a word', () => {
  test('an exact word, or another form of it, is a full match', () => {
    expect(matchWord(word('locked'), 'locks')).toBe(QUALITY.exact);
  });

  test('a word being typed matches the start of a longer one', () => {
    expect(matchWord(word('reten', true), 'retention')).toBe(QUALITY.prefix);
    expect(matchWord(word('reten'), 'retention')).toBe(0);
  });

  test('"low" finds "slow", but short words are not stretched to other short words', () => {
    expect(matchWord(word('low'), 'slow')).toBe(QUALITY.oneSlip);
    expect(matchWord(word('low'), 'log')).toBe(0);
  });

  test('realistic typos still match', () => {
    expect(matchWord(word('retension'), 'retention')).toBeGreaterThan(0);
    expect(matchWord(word('recodring'), 'recording')).toBeGreaterThan(0);
    expect(matchWord(word('audoi'), 'audio')).toBeGreaterThan(0);
    expect(matchWord(word('jurisdiciton'), 'jurisdiction')).toBeGreaterThan(0);
    expect(matchWord(word('qualty'), 'quality')).toBeGreaterThan(0);
  });

  test('two slips need a long word', () => {
    expect(matchWord(word('retantoin'), 'retention')).toBe(QUALITY.twoSlips);
    expect(matchWord(word('dsik'), 'disk')).toBe(QUALITY.oneSlip);
    expect(matchWord(word('dxsx'), 'disk')).toBe(0);
  });
});

test('the matched words of a text are marked, the rest left as it is', () => {
  const segments = markSegments('When the disk is too slow', parseQuery('disk too low'));
  expect(segments.filter((segment) => segment.hit).map((segment) => segment.text)).toEqual([
    'disk',
    'slow',
  ]);
  expect(segments.map((segment) => segment.text).join('')).toBe('When the disk is too slow');
});

describe('short words', () => {
  test('slip only by a letter left out or two swapped', () => {
    expect(matchWord(word('low'), 'slow')).toBe(QUALITY.oneSlip);
    expect(matchWord(word('audo'), 'audio')).toBe(QUALITY.oneSlip);
    expect(matchWord(word('dsik'), 'disk')).toBe(QUALITY.oneSlip);
    expect(matchWord(word('zone'), 'one')).toBe(0);
    expect(matchWord(word('user'), 'use')).toBe(0);
    expect(matchWord(word('dark'), 'mark')).toBe(0);
    expect(matchWord(word('lock'), 'look')).toBe(0);
  });

  test('a small word still being typed counts as the start of a longer one only', () => {
    const [the] = parseQuery('the').words;
    if (!the) throw new Error('no word');
    expect(matchWord(the, 'theme')).toBe(QUALITY.prefix);
    expect(matchWord(the, 'the')).toBe(0);
    expect(parseQuery('the ').words).toEqual([]);
  });
});

test('a query typed with the Russian layout on reads as the Latin keys', () => {
  expect(fromRussianLayout('вшыл')).toBe('disk');
  expect(fromRussianLayout('ВШЫЛ ещщ дщц')).toBe('disk too low');
  expect(fromRussianLayout('disk')).toBeNull();
});
