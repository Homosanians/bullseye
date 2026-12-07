import { render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { EventHit } from '../../api/types';
import { EventDetails } from './EventDetails';
import { ZoneClock } from '../zoneClock';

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
  render(<EventDetails hit={value} clock={new ZoneClock('UTC')} full />);

test('a detection found on a second look says so in plain words', () => {
  details(hit(true));

  expect(screen.getByText('Noticed')).toBeInTheDocument();
  expect(
    screen.getByText('Found later, when Bullseye looked at the recording again'),
  ).toBeInTheDocument();
});

test('any other detection says nothing of it', () => {
  details(hit());

  expect(screen.queryByText('Noticed')).toBeNull();
});

test('an event seen while the PTZ camera was turned says the zone was not checked, as a muted second line', () => {
  const turned = hit();
  details({ ...turned, details: { ...turned.details, ptzAway: true } });

  const note = screen.getByText('Camera was turned; the zone was not checked');
  // KeyValueList's detail: the muted second line under the What row, never joined to its value.
  expect(note.tagName).toBe('DD');
  expect(note.closest('div')?.textContent).toContain('Person');
  expect(note.textContent).not.toContain('·');
});

test('an event seen at home says nothing of the camera', () => {
  details(hit());

  expect(screen.queryByText('Camera was turned; the zone was not checked')).toBeNull();
});

test("on a phone's sheet an event seen while the PTZ camera was turned says so on a muted line", () => {
  const turned = hit();
  const { container } = render(
    <EventDetails
      hit={{ ...turned, details: { ...turned.details, ptzAway: true } }}
      clock={new ZoneClock('UTC')}
      full={false}
    />,
  );

  const note = screen.getByText('Camera was turned; the zone was not checked');
  // A line of its own, never joined to anything by a separator.
  expect(note.tagName).toBe('P');
  expect(container.textContent).not.toContain('·');
});

test("on a phone's sheet an event seen at home says nothing of the camera", () => {
  render(<EventDetails hit={hit()} clock={new ZoneClock('UTC')} full={false} />);

  expect(screen.queryByText('Camera was turned; the zone was not checked')).toBeNull();
});
