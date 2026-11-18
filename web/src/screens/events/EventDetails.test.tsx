import { render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { EventHit } from '../../api/types';
import { EventDetails } from './EventDetails';
import type { ZoneClock } from '../zoneClock';

vi.mock('../../modules/ModuleSearchFilters', () => ({
  HitActions: () => null,
  HitRead: () => null,
  useModuleOwns: () => false,
}));

const hit = (foundLater?: boolean): EventHit =>
  ({
    event: {
      id: 'e1',
      source: 'server_analytics',
      kind: 'person',
      cameraId: 'gate',
      severity: 'info',
      start: '2026-11-18T10:00:00Z',
      end: '2026-11-18T10:00:05Z',
      message: 'Detector: person',
    },
    details: {
      rule: null,
      objectClass: 'person',
      confidence: 0.8,
      timeSource: null,
      ...(foundLater === undefined ? {} : { foundLater }),
    },
    footage: 'available',
  }) as unknown as EventHit;

const details = (value: EventHit) =>
  render(<EventDetails hit={value} clock={{} as ZoneClock} full />);

test('a detection found on a second look says so in plain words', () => {
  details(hit(true));

  expect(screen.getByText('Noticed')).toBeInTheDocument();
  expect(
    screen.getByText('Found later, when the box looked at the recording again'),
  ).toBeInTheDocument();
});

test('any other detection says nothing of it', () => {
  details(hit());

  expect(screen.queryByText('Noticed')).toBeNull();
});
