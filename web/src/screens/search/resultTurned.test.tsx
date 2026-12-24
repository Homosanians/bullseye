import { render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { EventHit } from '../../api/types';
import { ResultCard } from './ResultCard';
import { ResultRow } from './ResultRow';

vi.mock('../../modules/ModuleSearchFilters', () => ({
  HitRead: () => null,
  useModuleOwns: () => false,
}));
vi.mock('../../search/useStill', () => ({
  useEventStill: () => undefined,
  useStill: () => null,
}));

const NOTE = 'Camera was turned; the zone was not checked';

// Seen while its PTZ camera was turned: the note is for the opened event's details only
// (patterns/events.md, Camera was turned), never under every card or row of the feed.
const turned = {
  event: {
    id: 'e1',
    source: 'server_analytics',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start: '2026-11-22T14:05:12Z',
    end: '2026-11-22T14:05:20Z',
    message: 'Detector: person',
  },
  details: { rule: null, objectClass: 'person', confidence: 0.8, timeSource: null, ptzAway: true },
  footage: 'expired',
} as unknown as EventHit;

test('a card seen while the PTZ camera was turned carries no note', () => {
  render(<ResultCard hit={turned} cameraName="Gate" onOpen={() => undefined} tag={null} />);

  expect(screen.getByRole('button')).toBeInTheDocument();
  expect(screen.queryByText(NOTE)).toBeNull();
});

test('a row seen while the PTZ camera was turned carries no note', () => {
  render(<ResultRow hit={turned} cameraName="Gate" onOpen={() => undefined} tag={null} />);

  expect(screen.getByRole('button')).toBeInTheDocument();
  expect(screen.queryByText(NOTE)).toBeNull();
});
