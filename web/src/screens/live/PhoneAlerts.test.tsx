import { render, screen, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { ZoneClock } from '../zoneClock';
import { PhoneAlerts, type TodayAlerts } from './PhoneAlerts';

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
  const pictures = within(screen.getByRole('list', { name: 'Recent alerts' })).getAllByRole(
    'button',
  );
  const kinds = pictures.map((picture) =>
    picture.querySelector('[data-kind-badge] [data-kind-icon]')?.getAttribute('data-kind-icon'),
  );
  expect(kinds).toEqual(['person', 'vehicle']);
  expect(pictures[0]?.querySelector('svg.lucide-kind-person-walking')).not.toBeNull();
});
