import { render, screen, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { ZoneClock } from '../zoneClock';
import { AlertTypeChips, PhoneAlerts, type TodayAlerts } from './PhoneAlerts';
import { setLivePrefs } from './livePrefs';

const START = Date.UTC(2026, 10, 4, 9, 0);

function alert(id: string, kind: string, minutes: number): BoxEventModel {
  const start = START + minutes * 60_000;
  return {
    id,
    source: 'onvif_profile_m',
    kind,
    cameraId: 'gate',
    severity: 'info',
    start: new Date(start).toISOString(),
    end: new Date(start + 30_000).toISOString(),
    message: 'Gate: event',
  };
}

const fetch404: Fetch = () => Promise.resolve(new Response(null, { status: 404 }));

function todayOf(alerts: BoxEventModel[]): TodayAlerts {
  return {
    alerts,
    types: [
      {
        key: 'onvif_profile_m.person',
        source: 'onvif_profile_m',
        kind: 'person',
        label: 'Person',
        count: alerts.length,
      },
    ],
    partial: false,
    filter: null,
    toggle: () => undefined,
    failed: false,
  };
}

test("each alert's picture shows its kind's glyph in a badge at its top left", () => {
  const fetch: Fetch = () => Promise.resolve(new Response(null, { status: 404 }));
  const today: TodayAlerts = {
    alerts: [alert('a', 'person', 2), alert('b', 'vehicle', 1)],
    types: [],
    partial: false,
    filter: null,
    toggle: () => undefined,
    failed: false,
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <PhoneAlerts
        today={today}
        nameOf={() => 'Gate'}
        clock={new ZoneClock('UTC')}
        onOpen={() => undefined}
      />
    </ApiContext>,
  );
  const pictures = within(screen.getByRole('list', { name: 'Recent detections' })).getAllByRole(
    'button',
  );
  const kinds = pictures.map((picture) =>
    picture.querySelector('[data-kind-badge] [data-kind-icon]')?.getAttribute('data-kind-icon'),
  );
  expect(kinds).toEqual(['person', 'vehicle']);
  expect(pictures[0]?.querySelector('svg.lucide-kind-person-walking')).not.toBeNull();
});

// Alerts is no fixed list any more. The strip opens on Detections, the app's default.
test('the strip lists Detections when no choice is given, and says so', () => {
  render(
    <ApiContext value={createApiClient({ fetch: fetch404 })}>
      <PhoneAlerts
        today={todayOf([])}
        nameOf={() => 'Gate'}
        clock={new ZoneClock('UTC')}
        onOpen={() => undefined}
      />
    </ApiContext>,
  );
  expect(screen.getByRole('region', { name: 'Detections today' })).toBeInTheDocument();
  expect(screen.getByText('No detections today')).toBeInTheDocument();
});

test('the type chips are named for what the strip lists, never Alerts', () => {
  const { rerender } = render(
    <AlertTypeChips show="detections" today={todayOf([alert('a', 'person', 1)])} />,
  );
  expect(screen.getByRole('group', { name: 'Detection types' })).toBeInTheDocument();
  rerender(<AlertTypeChips show="all" today={todayOf([alert('a', 'person', 1)])} />);
  expect(screen.getByRole('group', { name: 'Event types' })).toBeInTheDocument();
});

test('a saved filter chosen is named by its name over the strip and when it is empty', () => {
  render(
    <ApiContext value={createApiClient({ fetch: fetch404 })}>
      <PhoneAlerts
        show="all"
        savedName="Gate"
        today={todayOf([])}
        nameOf={() => 'Gate'}
        clock={new ZoneClock('UTC')}
        onOpen={() => undefined}
      />
    </ApiContext>,
  );
  expect(screen.getByRole('region', { name: 'Gate today' })).toBeInTheDocument();
  expect(screen.getByText('Nothing in Gate today')).toBeInTheDocument();
});

test('a picture says what pressing it does: opens its camera, or, where events do not open their camera, plays every camera', () => {
  const view = () =>
    render(
      <ApiContext value={createApiClient({ fetch: fetch404 })}>
        <PhoneAlerts
          today={todayOf([alert('a', 'person', 1)])}
          nameOf={() => 'Gate'}
          clock={new ZoneClock('UTC')}
          onOpen={() => undefined}
        />
      </ApiContext>,
    );
  setLivePrefs({ eventsOpenCamera: true });
  const first = view();
  expect(screen.getByRole('button', { name: /Open Gate at this time$/ })).toBeInTheDocument();
  first.unmount();
  setLivePrefs({ eventsOpenCamera: false });
  view();
  expect(
    screen.getByRole('button', { name: /, Gate, .*\. Play every camera at this time$/ }),
  ).toBeInTheDocument();
  setLivePrefs({ eventsOpenCamera: true });
});
