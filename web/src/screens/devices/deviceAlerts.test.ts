import { expect, test } from 'vitest';
import type { Device, DeviceStream, Health } from '../../api/types';
import {
  EMPTY_FILTERS,
  alertsByCamera,
  applyFilters,
  devicesHref,
  facets,
  parseDevicesPath,
} from './deviceFilters';

/*
 * The "with alerts" filter and the alerts by camera. An alert comes from the health report, a
 * status from the connection: the filter is a group of its own and never a status.
 */

const stream: DeviceStream = {
  role: 'main',
  state: 'receiving',
  codec: 'avc1.64001E',
  width: 2560,
  height: 1440,
  frameRate: 15,
  gopSeconds: 2,
  bitrateKbps: 500,
};

function device(id: string, status: Device['status'] = 'online'): Device {
  return {
    id,
    kind: 'camera',
    name: id,
    status,
    model: 'Dome 2K',
    address: '192.0.2.20',
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'always',
    streams: [stream],
  };
}

const ALL = [device('gate'), device('yard'), device('hall', 'unreachable'), device('cellar')];
const NONE = new Set<string>();

const alert = (cameraId: string | null, kind: string) => ({
  kind,
  severity: 'error' as const,
  message: 'words',
  cameraId,
  since: '2026-10-24T08:00:00Z',
});

test('alerts are grouped by the camera they name, and an alert about no camera is left out', () => {
  const health: Health = {
    status: 'error',
    storage: null,
    alerts: [
      alert('hall', 'camera-refused'),
      alert(null, 'disk-too-slow'),
      alert('gate', 'stream-stopped'),
      alert('hall', 'camera-not-recorded'),
    ],
  };
  const byCamera = alertsByCamera(health);
  expect([...byCamera.keys()]).toEqual(['hall', 'gate']);
  expect(byCamera.get('hall')?.map((a) => a.kind)).toEqual([
    'camera-refused',
    'camera-not-recorded',
  ]);
  expect(alertsByCamera(null).size).toBe(0);
});

test('an info alert is no alert of the camera: only warnings and errors are grouped', () => {
  const health: Health = {
    status: 'ok',
    storage: null,
    alerts: [
      { ...alert('gate', 'camera-clock-rate-corrected'), severity: 'info' },
      { ...alert('yard', 'stream-stopped'), severity: 'warning' },
      { ...alert('hall', 'camera-refused'), severity: 'error' },
    ],
  };
  expect([...alertsByCamera(health).keys()]).toEqual(['yard', 'hall']);
  // A camera with an info alert and a warning keeps only the warning.
  health.alerts.push({ ...alert('yard', 'camera-clock-rate-corrected'), severity: 'info' });
  expect(
    alertsByCamera(health)
      .get('yard')
      ?.map((a) => a.kind),
  ).toEqual(['stream-stopped']);
});

test('"with alerts" keeps the cameras with an alert, whatever their status', () => {
  const alerted = new Set(['gate', 'hall']);
  const shown = (filters: Partial<typeof EMPTY_FILTERS>) =>
    applyFilters(ALL, { ...EMPTY_FILTERS, ...filters }, NONE, alerted).map((d) => d.id);
  expect(shown({ alerts: true })).toEqual(['gate', 'hall']);
  // It narrows like another group: online and with alerts is the gate only.
  expect(shown({ alerts: true, status: ['online'] })).toEqual(['gate']);
  expect(shown({})).toEqual(['gate', 'yard', 'hall', 'cellar']);
});

test('the alerts facet counts the cameras with an alert among those the other groups keep', () => {
  const alerted = new Set(['gate', 'hall']);
  expect(facets(ALL, EMPTY_FILTERS, NONE, alerted).alerts).toEqual({ count: 2, checked: false });
  // Its own box does not narrow its count; the other groups do.
  const online = { ...EMPTY_FILTERS, alerts: true, status: ['online' as const] };
  expect(facets(ALL, online, NONE, alerted).alerts).toEqual({ count: 1, checked: true });
  // The status counts leave the alerts group in: checking "with alerts" narrows them.
  const only = facets(ALL, { ...EMPTY_FILTERS, alerts: true }, NONE, alerted);
  expect(only.status.find((o) => o.value === 'online')?.count).toBe(1);
  expect(only.status.find((o) => o.value === 'unreachable')?.count).toBe(1);
});

test('the alerts filter is written as alerts=with and read back', () => {
  const href = devicesHref({
    filters: { ...EMPTY_FILTERS, alerts: true },
    view: 'list',
    sort: null,
    openId: null,
  });
  expect(href).toBe('#/devices?alerts=with');
  expect(parseDevicesPath('?alerts=with').filters.alerts).toBe(true);
  expect(parseDevicesPath('?alerts=other').filters.alerts).toBe(false);
});
