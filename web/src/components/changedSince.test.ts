import { expect, test } from 'vitest';
import { changedSince } from './changedSince';

test('a field left alone since it was sent shows what is stored', () => {
  const sent = { rate: 30, size: 'big' };
  expect(changedSince(sent, sent, { rate: 20, size: 'big' })).toEqual({ rate: 20, size: 'big' });
});

test('a field changed since stays, and the others show what is stored', () => {
  expect(
    changedSince({ rate: 30, size: 'small' }, { rate: 30, size: 'big' }, { rate: 20, size: 'big' }),
  ).toEqual({ rate: 20, size: 'small' });
});

test('a field only one of them has counts too', () => {
  const none: Partial<Record<'a' | 'b', number>> = {};
  expect(changedSince({ a: 1, b: 2 }, { a: 1 }, none)).toEqual({ b: 2 });
  expect(changedSince(none, { a: 1 }, { a: 1 })).toEqual({ a: undefined });
});
