import { expect, test } from 'vitest';
import type { Coverage } from '../api/types';
import { joinCoverage } from './coverageBlocks';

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
