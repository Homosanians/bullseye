import { render } from '@testing-library/react';
import { beforeEach, expect, test, vi } from 'vitest';
import type { EventHit } from '../../api/types';
import { ResultCard } from './ResultCard';
import { ResultRow } from './ResultRow';

const asked = vi.hoisted(() => vi.fn());
const still = vi.hoisted(() => ({ reason: 'no-recording' }));
vi.mock('../../modules/ModuleSearchFilters', () => ({
  HitRead: () => null,
  useModuleOwns: () => false,
}));
vi.mock('../../search/useStill', () => ({
  useEventStill: (event: unknown, kept: unknown) => {
    asked(event, kept);
    return { url: '/s', atMs: 0, eventMs: 0, ...(kept === null ? {} : { keptUrl: '/kept' }) };
  },
  useStill: (url: string | null) =>
    url === null
      ? null
      : url === '/kept'
        ? { kind: 'picture', url: 'blob:kept', keyframeAt: null }
        : { kind: 'none', reason: still.reason },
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
  still.reason = 'no-recording';
});

test.each([
  ['card', ResultCard],
  ['row', ResultRow],
] as const)('a %s with no picture is the dark tile, with no words under its chips', (_, Result) => {
  for (const footage of ['available', 'expired', 'not-allowed']) {
    const slot = show(Result, hit({ footage })).querySelector('[data-still]');
    expect(slot, footage).toHaveAttribute('data-still-overlaid');
    expect(slot?.querySelector('[data-still-words]'), footage).toBeNull();
    expect(slot?.querySelector('[data-still-glyph] svg'), footage).not.toBeNull();
  }
});

test.each([
  ['card', ResultCard],
  ['row', ResultRow],
] as const)('a %s asks for the picture kept of its object', (_, Result) => {
  const found = hit({ details: { keptPictureOf: 'o1' } });
  show(Result, found);
  expect(asked).toHaveBeenLastCalledWith(found.event, 'o1');

  // The object alone is no picture: the server names only one that is kept.
  show(Result, hit({ details: { objectId: 'o1' } }));
  expect(asked.mock.lastCall?.[1]).toBeNull();

  // A feed row says itself whether a picture was kept: one without is not asked for.
  show(Result, hit({ feedRow: { objectId: 'o2', bestFrame: 'x' } }));
  expect(asked.mock.lastCall?.[1]).toBe('o2');
  show(Result, hit({ feedRow: { objectId: 'o3' } }));
  expect(asked.mock.lastCall?.[1]).toBeNull();
});

test.each([
  ['card', ResultCard],
  ['row', ResultRow],
] as const)('a %s of a camera with no footage left shows the picture that is kept', (_, Result) => {
  const slot = show(
    Result,
    hit({ footage: 'expired', details: { keptPictureOf: 'o1' } }),
  ).querySelector('[data-still]');
  expect(slot?.querySelector('img')).toHaveAttribute('src', 'blob:kept');
  expect(slot?.querySelector('[data-still-no-video]')).not.toBeNull();
});

test.each([
  ['card', ResultCard],
  ['row', ResultRow],
] as const)(
  'a %s says "no video" only when there is none, not for a slow recorder',
  (_, Result) => {
    const glyph = (over: object) =>
      show(Result, hit(over)).querySelector('[data-still-glyph] svg')?.getAttribute('class');
    expect(glyph({ footage: 'expired' })).toContain('video-off');
    expect(glyph({})).toContain('video-off');
    still.reason = 'busy';
    expect(glyph({})).not.toContain('video-off');
  },
);
