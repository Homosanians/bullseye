import type { Device, HealthAlert } from '../api/types';
import { StatusText } from '../components/ActionLinks';
import { StatusDot } from '../components/StatusDot';
import { AlertBadge } from '../screens/devices/AlertBadge';
import { DeviceRows } from '../screens/devices/DeviceRows';
import { DoDont } from './DoDont';

/*
 * The cameras on a phone (variant A; patterns/devices.md, The screen): one dense row each, the
 * sorted column's value at its end, a warning's glyph in the dot's place. Beside the card it replaced,
 * whose Warning pill lay over the status word. Drawn at a phone's width, 360 px.
 */

const PHONE = { width: 360, maxWidth: '100%' } as const;
const noop = () => undefined;

function camera(
  id: string,
  name: string,
  model: string,
  host: number,
  width: number,
  height: number,
  status: Device['status'] = 'online',
): Device {
  const main = {
    role: 'main' as const,
    state: 'receiving' as const,
    codec: 'hvc1.1.6.L150.90',
    width,
    height,
    frameRate: 20,
    gopSeconds: 2,
    bitrateKbps: 6000,
  };
  return {
    id,
    kind: 'camera',
    name,
    status,
    model,
    address: `192.0.2.${String(host)}`,
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'always',
    streams: [main],
  };
}

const DEVICES: Device[] = [
  camera('bakery', 'Bakery', 'Dome 2K', 31, 2560, 1440, 'unreachable'),
  camera('gate', 'Gate', 'Bullet 4K', 21, 3840, 2160),
  camera('porch', 'Porch by the side door', 'Doorbell HD', 24, 1280, 720),
  camera('yard', 'Yard', 'Dome 2K', 22, 2560, 1440),
];

const WARNING: HealthAlert[] = [
  {
    kind: 'camera-needs-login',
    severity: 'warning',
    message: 'Bakery needs its login.',
    cameraId: 'bakery',
    since: '2026-11-28T08:00:00Z',
  },
];
const ALERTS = new Map([['bakery', WARNING]]);

/** The card it replaced, as it drew on a touch screen: the pill's 44 px target over the status. */
function OverlappingCard() {
  return (
    <div
      style={{
        ...PHONE,
        display: 'grid',
        gap: 'var(--space-0-5)',
        padding: 'var(--space-3)',
        border: 'var(--border-width) solid var(--color-border)',
        borderRadius: 'var(--radius-card)',
      }}
    >
      <span
        style={{ display: 'flex', gap: 'var(--space-2)', fontWeight: 'var(--font-weight-bold)' }}
      >
        Bakery
        <span style={{ marginBottom: 'calc(-1 * var(--space-4))' }}>
          <AlertBadge name="Bakery" alerts={WARNING} />
        </span>
      </span>
      <span style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-1-5)' }}>
        <StatusDot tone="danger" />
        <StatusText tone="danger">Unreachable</StatusText>
      </span>
    </div>
  );
}

export function DevicePhoneRowsSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div style={PHONE}>
            <DeviceRows
              label="Devices, sorted by resolution"
              devices={DEVICES}
              endColumn="resolution"
              selectedId={null}
              needsLogin={new Set()}
              alerts={ALERTS}
              onSelect={noop}
            />
          </div>
        ),
        why: 'one row a camera: the dot, or a warning’s glyph in its place (its 44 px target laid over the padding and the gap), so every name starts at the same x, the name cut short, the status, and the sorted column’s value at the end; Show picks another.',
      }}
      bad={{
        example: <OverlappingCard />,
        why: 'a card a quarter of the screen tall, no resolution, and the Warning pill laid over "Unreachable"; nor a glyph in a 44 px column of its own that pushes every row’s name right.',
      }}
    />
  );
}
