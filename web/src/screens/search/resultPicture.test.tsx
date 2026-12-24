import { render } from '@testing-library/react';
import { beforeEach, expect, test, vi } from 'vitest';
import type { EventHit } from '../../api/types';
import { ResultCard } from './ResultCard';
import { ResultRow } from './ResultRow';

const asked = vi.hoisted(() => vi.fn());
vi.mock('../../modules/ModuleSearchFilters', () => ({
  HitRead: () => null,
  useModuleOwns: () => false,
}));
vi.mock('../../search/useStill', () => ({
  useEventStill: (event: unknown, kept: unknown) => {
    asked(event, kept);
    return { url: '/s', atMs: 0, eventMs: 0 };
  },
  useStill: (url: string | null) =>
    url === null ? null : { kind: 'none', reason: 'no-recording' },
}));

const hit = (over: object) =>
  ({
    event: {
      id: 'e1',
      source: 'server_analytics',
      kind: 'person',
      cameraId: 'gate',
      severity: 'info',
      start: '2026-11-22T14:05:12Z',
      end: '2026-11-22T14:05:20Z',
      message: '',
    },
    details: { rule: null, objectClass: 'person', confidence: null, timeSource: null },
    footage: 'available',
    ...over,
  }) as unknown as EventHit;

const show = (Result: typeof ResultCard, one: EventHit) =>
  render(<Result hit={one} cameraName="Gate" onOpen={() => undefined} tag={null} />).container;

beforeEach(() => {
  asked.mockClear();
});

test.each([
  ['card', ResultCard],
  ['row', ResultRow],
] as const)('a %s with no picture is the dark tile, with no words under its chips', (_, Result) => {
  for (const footage of ['available', 'expired', 'not-allowed']) {
    const slot = show(Result as typeof ResultCard, hit({ footage })).querySelector('[data-still]');
    expect(slot, footage).toHaveAttribute('data-still-overlaid');
    expect(slot?.querySelector('[data-still-words]'), footage).toBeNull();
    expect(slot?.querySelector('[data-still-glyph] svg'), footage).not.toBeNull();
  }
});

test.each([
  ['card', ResultCard],
  ['row', ResultRow],
] as const)('a %s asks for the picture kept of its object', (_, Result) => {
  const found = hit({ details: { objectId: 'o1' } });
  show(Result as typeof ResultCard, found);
  expect(asked).toHaveBeenLastCalledWith(found.event, 'o1');

  // A feed row says itself whether a picture was kept: one without is not asked for.
  show(Result as typeof ResultCard, hit({ feedRow: { objectId: 'o2', bestFrame: 'x' } }));
  expect(asked.mock.lastCall?.[1]).toBe('o2');
  show(Result as typeof ResultCard, hit({ feedRow: { objectId: 'o3' } }));
  expect(asked.mock.lastCall?.[1]).toBeNull();
});
