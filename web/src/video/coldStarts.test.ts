import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ColdStarts, TURN_LIMIT_MS } from './coldStarts';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

test('at most the limit decode their first picture at once, the others in their place order as turns end', () => {
  const turns = new ColdStarts(2);
  const went: string[] = [];
  const ends = new Map<string, () => void>();
  for (const [name, order] of [
    ['c', 2],
    ['a', 0],
    ['d', 3],
    ['b', 1],
  ] as const) {
    ends.set(
      name,
      turns.take(() => went.push(name), order),
    );
  }

  // The first two to ask go at once; the others wait, the tile placed first going first.
  expect(went).toEqual(['c', 'a']);
  ends.get('a')?.();
  expect(went).toEqual(['c', 'a', 'b']);
  ends.get('a')?.();
  expect(went).toEqual(['c', 'a', 'b']);
  ends.get('c')?.();
  expect(went).toEqual(['c', 'a', 'b', 'd']);
});

test('a tile that gives up its wait never gets a turn, and holds nobody up', () => {
  const turns = new ColdStarts(1);
  const went: string[] = [];
  const first = turns.take(() => went.push('first'));
  const second = turns.take(() => went.push('second'));
  turns.take(() => went.push('third'));

  second();
  first();

  expect(went).toEqual(['first', 'third']);
});

test('a turn that is never given back ends by itself after the turn limit', () => {
  const turns = new ColdStarts(1);
  const went: string[] = [];
  turns.take(() => went.push('stuck'));
  turns.take(() => went.push('next'));

  vi.advanceTimersByTime(TURN_LIMIT_MS - 1);
  expect(went).toEqual(['stuck']);
  vi.advanceTimersByTime(1);
  expect(went).toEqual(['stuck', 'next']);
});
