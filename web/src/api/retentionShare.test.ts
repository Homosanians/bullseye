import { expect, test } from 'vitest';
import { allocateBudgets, type ShareCamera } from './retentionShare';

const camera = (id: string, main: number | null, sub: number | null): ShareCamera => ({
  id,
  main,
  sub,
  hasRate: true,
  share: 30,
  split: 'time',
});

const cameras = [camera('gate', 1000, 100), camera('yard', 800, 200), camera('shed', 500, 10)];

test('the same history by time gives every camera the same low quality days and the share of them for high quality', () => {
  const budgets = allocateBudgets(cameras, 100_000, 'equal_time');

  const days = (id: string) =>
    (budgets.get(id)?.sub ?? 0) / (cameras.find((c) => c.id === id)?.sub ?? 1);
  expect(days('gate')).toBeCloseTo(days('yard'), 9);
  expect(days('gate')).toBeCloseTo(days('shed'), 9);
  expect((budgets.get('shed')?.main ?? 0) / 500).toBeCloseTo(days('shed') * 0.3, 9);
  const total = [...budgets.values()].reduce((sum, own) => sum + own.main + own.sub, 0);
  expect(total).toBeCloseTo(100_000, 6);
});

test('the same space gives every camera the same bytes', () => {
  const budgets = allocateBudgets(cameras, 90_000, 'equal_space');

  for (const own of budgets.values()) expect(own.main + own.sub).toBeCloseTo(30_000, 6);
});

test('a split by space gives the main stream its share of the camera, and mixed splits keep the same history', () => {
  const mixed = [
    { ...camera('gate', 1000, 100), split: 'space' as const, share: 60 },
    ...cameras.slice(1),
  ];

  const budgets = allocateBudgets(mixed, 100_000, 'equal_time');

  const gate = budgets.get('gate') ?? { main: 0, sub: 0 };
  expect(gate.main / (gate.main + gate.sub)).toBeCloseTo(0.6, 9);
  expect(gate.sub / 100).toBeCloseTo((budgets.get('yard')?.sub ?? 0) / 200, 9);
});

test('a camera without a rate counts the mean of the others, and a camera with one stream gets that stream', () => {
  const fresh = { ...camera('new', 700, 70), hasRate: false };
  const solo = camera('solo', 400, null);

  const budgets = allocateBudgets([...cameras, fresh, solo], 100_000, 'equal_time');

  expect(budgets.get('new')?.main).toBeGreaterThan(0);
  expect(budgets.get('solo')?.sub).toBe(0);
  expect((budgets.get('solo')?.main ?? 0) / 400).toBeCloseTo(
    (budgets.get('gate')?.sub ?? 0) / 100,
    9,
  );
});

test('nothing is given out of an empty pool', () => {
  expect(allocateBudgets(cameras, 0, 'equal_time').get('gate')).toEqual({ main: 0, sub: 0 });
  expect(allocateBudgets([], 10, 'equal_space').size).toBe(0);
});
