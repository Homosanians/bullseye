import { expect, test } from 'vitest';
import type { Coverage } from '../api/types';
import { joinCoverage, readBlocks } from './coverageBlocks';
import { BlockStore, FINE_BLOCK_MS } from './timeline/timeBlocks';

const block = (start: string, end: string): Coverage => ({
  streams: [{ role: 'main', ranges: [{ start, end }] }],
  drops: [{ role: 'main', start, end, cause: 'writerBehind' }],
});

test('blocks put end to end draw no seam where their ranges meet', () => {
  const joined = joinCoverage([
    block('2026-11-05T12:00:00.000Z', '2026-11-05T18:00:00.000Z'),
    block('2026-11-05T06:00:00.000Z', '2026-11-05T12:00:00.000Z'),
  ]);
  expect(joined.streams).toEqual([
    {
      role: 'main',
      ranges: [{ start: '2026-11-05T06:00:00.000Z', end: '2026-11-05T18:00:00.000Z' }],
    },
  ]);
  expect(joined.drops).toEqual([
    {
      role: 'main',
      start: '2026-11-05T06:00:00.000Z',
      end: '2026-11-05T18:00:00.000Z',
      cause: 'writerBehind',
    },
  ]);
});

test('a hole between blocks stays a hole', () => {
  const joined = joinCoverage([
    block('2026-11-05T06:00:00.000Z', '2026-11-05T11:00:00.000Z'),
    block('2026-11-05T12:00:00.000Z', '2026-11-05T18:00:00.000Z'),
  ]);
  expect(joined.streams[0]?.ranges).toHaveLength(2);
});

test('a camera of the grid with no block yet gives no time of ask, and the grid still has one', async () => {
  const store = new BlockStore(10, 4, () => 5_000);
  const start = 0;
  store.ask(`coverage|gate|${String(FINE_BLOCK_MS)}|${String(start)}`, () =>
    Promise.resolve(block('1970-01-01T00:00:00.000Z', '1970-01-01T01:00:00.000Z')),
  );
  // The other camera's block failed: the block is drawn with the one that answered.
  store.ask(`coverage|yard|${String(FINE_BLOCK_MS)}|${String(start)}`, () =>
    Promise.reject(new Error('down')),
  );
  await new Promise((resolve) => setTimeout(resolve, 0));
  const read = readBlocks(
    store,
    '*:gate,yard',
    [
      { id: 'gate', streams: ['main'] },
      { id: 'yard', streams: ['main'] },
    ],
    [start],
    [start],
    FINE_BLOCK_MS,
    6_000,
  );
  expect(read.loaded?.askedMs).toBe(5_000);
  expect(read.loaded?.each?.find((one) => one.deviceId === 'yard')?.askedMs).toBeUndefined();
});
