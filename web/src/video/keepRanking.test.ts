import { expect, test } from 'vitest';
import { KeepRanking, OFF_SCREEN_RANK } from './keepRanking';

test('a tile in view keeps its place in the grid; one out of view ranks after every tile in view, nearest first', () => {
  const ranking = new KeepRanking();
  const ranks = new Map<string, number>();
  const join = (id: string, order: number, seen: boolean) =>
    ranking.join(order, seen, (rank) => ranks.set(id, rank));
  const a = join('a', 0, false);
  join('b', 5, true);
  join('c', 6, true);
  join('d', 9, false);
  join('e', 20, false);
  ranking.recompute();

  expect(ranks.get('b')).toBe(5);
  expect(ranks.get('c')).toBe(6);
  // The distance to the nearest tile in view: a is 5 away, d is 3, e is 14.
  expect(ranks.get('a')).toBe(OFF_SCREEN_RANK + 5);
  expect(ranks.get('d')).toBe(OFF_SCREEN_RANK + 3);
  expect(ranks.get('e')).toBe(OFF_SCREEN_RANK + 14);

  // The tile a comes into view: it ranks by its place, and the others are measured from it too.
  a.seen(true);
  expect(ranks.get('a')).toBe(0);
  expect(ranks.get('d')).toBe(OFF_SCREEN_RANK + 3);
  expect(ranks.get('e')).toBe(OFF_SCREEN_RANK + 14);
});

test('a tile that leaves the ranking is no longer counted', () => {
  const ranking = new KeepRanking();
  const ranks: number[] = [];
  const near = ranking.join(10, true, () => undefined);
  ranking.join(0, false, (rank) => ranks.push(rank));
  ranking.recompute();
  expect(ranks.at(-1)).toBe(OFF_SCREEN_RANK + 10);
  near.leave();
  expect(ranks.at(-1)).toBe(OFF_SCREEN_RANK);
});
