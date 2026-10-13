import { BellRing, Cctv, Plus, Webcam, type LucideIcon } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { useApi } from '../api/context';
import type { Device, DeviceKind, DeviceStatus, LinkQuality } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { SearchField } from '../components/SearchField';
import { StatusDot, type StatusTone } from '../components/StatusDot';
import { Table, type SortState, type TableColumn } from '../components/Table';
import { Status } from '../components/Status';
import { Toast, ToastRegion, ToastRow } from '../components/Toast';
import { AdoptModal } from './AdoptModal';
import { describeError } from './errors';
import { LINK_QUALITY_LABEL, RECORDING_MODE_LABEL, STATUS_LABEL, formatLastEvent } from './format';
import styles from './screens.module.css';

const KIND: Record<DeviceKind, { icon: LucideIcon; label: string }> = {
  camera: { icon: Cctv, label: 'Camera' },
  bullet: { icon: Cctv, label: 'Bullet camera' },
  dome: { icon: Webcam, label: 'Dome camera' },
  turret: { icon: Webcam, label: 'Turret camera' },
  doorbell: { icon: BellRing, label: 'Doorbell' },
};

const STATUS_TONE: Record<DeviceStatus, StatusTone> = {
  online: 'success',
  connecting: 'warning',
  offline: 'danger',
};

const LINK_QUALITY_RANK: Record<LinkQuality, number> = { poor: 1, good: 2, excellent: 3 };

const text = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });

/** How each sortable column orders two devices, ascending. */
const COMPARE: Record<string, (a: Device, b: Device) => number> = {
  name: (a, b) => text.compare(a.name, b.name),
  status: (a, b) => text.compare(STATUS_LABEL[a.status], STATUS_LABEL[b.status]),
  model: (a, b) => text.compare(a.model, b.model),
  // The numeric collation orders 192.168.1.9 before 192.168.1.10.
  address: (a, b) => text.compare(a.address, b.address),
  linkQuality: (a, b) =>
    (a.linkQuality ? LINK_QUALITY_RANK[a.linkQuality] : 0) -
    (b.linkQuality ? LINK_QUALITY_RANK[b.linkQuality] : 0),
  lastEvent: (a, b) =>
    (a.lastEventAt ? Date.parse(a.lastEventAt) : 0) -
    (b.lastEventAt ? Date.parse(b.lastEventAt) : 0),
  recordingMode: (a, b) =>
    text.compare(RECORDING_MODE_LABEL[a.recordingMode], RECORDING_MODE_LABEL[b.recordingMode]),
};

function matches(device: Device, query: string): boolean {
  const needle = query.trim().toLowerCase();
  if (needle === '') return true;
  return [device.name, device.model, device.address].some((value) =>
    value.toLowerCase().includes(needle),
  );
}

function buildColumns(now: number): TableColumn<Device>[] {
  return [
    {
      key: 'dot',
      header: 'State',
      hideHeader: true,
      kind: 'dot',
      width: 24,
      render: (device) => <StatusDot tone={STATUS_TONE[device.status]} />,
    },
    {
      key: 'type',
      header: 'Type',
      kind: 'type',
      width: 60,
      render: (device) => (
        <>
          <Icon icon={KIND[device.kind].icon} />
          <span className="sr-only">{KIND[device.kind].label}</span>
        </>
      ),
    },
    { key: 'name', header: 'Name', width: 180, sortable: true, render: (device) => device.name },
    {
      key: 'status',
      header: 'Status',
      sortable: true,
      render: (device) => STATUS_LABEL[device.status],
    },
    { key: 'model', header: 'Model', sortable: true, render: (device) => device.model },
    { key: 'address', header: 'Address', sortable: true, render: (device) => device.address },
    {
      key: 'linkQuality',
      header: 'Link quality',
      sortable: true,
      render: (device) =>
        device.linkQuality === null ? (
          <span aria-label="Unknown">–</span>
        ) : (
          <span
            className={
              device.linkQuality === 'poor'
                ? styles.textDanger
                : device.linkQuality === 'excellent'
                  ? styles.textSuccess
                  : undefined
            }
          >
            {LINK_QUALITY_LABEL[device.linkQuality]}
          </span>
        ),
    },
    {
      key: 'lastEvent',
      header: 'Last event',
      sortable: true,
      render: (device) => formatLastEvent(device.lastEventAt, now),
    },
    {
      key: 'recordingMode',
      header: 'Recording mode',
      sortable: true,
      render: (device) => RECORDING_MODE_LABEL[device.recordingMode],
    },
  ];
}

type Load =
  | { status: 'loading' }
  | { status: 'failed'; error: unknown }
  | { status: 'ready'; devices: Device[]; at: number };

/** How long the "Camera added" toast stays unless the pointer or the focus holds it. */
const TOAST_MS = 8000;

export function Devices() {
  const api = useApi();
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const [query, setQuery] = useState('');
  const [sort, setSort] = useState<SortState | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [adopting, setAdopting] = useState(false);
  const [added, setAdded] = useState<Device | null>(null);

  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setLoad({ status: 'ready', devices, at: Date.now() });
      },
      (error: unknown) => {
        if (current) setLoad({ status: 'failed', error });
      },
    );
    return () => {
      current = false;
    };
  }, [api, attempt]);

  const devices = load.status === 'ready' ? load.devices : null;
  const loadedAt = load.status === 'ready' ? load.at : 0;
  const columns = useMemo(() => buildColumns(loadedAt), [loadedAt]);

  const rows = useMemo(() => {
    const visible = (devices ?? []).filter((device) => matches(device, query));
    const compare = sort ? COMPARE[sort.key] : undefined;
    if (!sort || !compare) return visible;
    const sign = sort.direction === 'ascending' ? 1 : -1;
    return [...visible].sort((a, b) => sign * compare(a, b));
  }, [devices, query, sort]);

  function toggleSort(key: string) {
    setSort((previous) =>
      previous?.key === key && previous.direction === 'ascending'
        ? { key, direction: 'descending' }
        : { key, direction: 'ascending' },
    );
  }

  return (
    <div className={styles.page}>
      <div className={styles.toolbar}>
        <SearchField
          label="Search devices"
          value={query}
          onChange={(event) => {
            setQuery(event.target.value);
          }}
        />
        <div className={styles.toolbarEnd}>
          <Button
            variant="primary"
            onClick={() => {
              setAdded(null);
              setAdopting(true);
            }}
          >
            <Icon icon={Plus} />
            Add camera
          </Button>
        </div>
      </div>

      {/* Always mounted, so that its text is a change a screen reader announces. */}
      <Status className={styles.message}>
        {load.status === 'loading' ? 'Loading devices…' : null}
      </Status>
      {load.status === 'failed' && (
        <div role="alert" className={`${styles.message} ${styles.messageError}`}>
          <span>The devices could not be loaded. {describeError(load.error).title}.</span>
          <Button
            onClick={() => {
              setLoad({ status: 'loading' });
              setAttempt((count) => count + 1);
            }}
          >
            Try again
          </Button>
        </div>
      )}
      {load.status === 'ready' && (
        <Table
          label="Devices"
          columns={columns}
          rows={rows}
          rowKey={(device) => device.id}
          selection={{
            columnKey: 'name',
            selectedKey: selectedId,
            onSelect: (id) => {
              setSelectedId((previous) => (previous === id ? null : id));
            },
          }}
          sort={sort}
          onSort={toggleSort}
          empty={query.trim() === '' ? 'No devices yet.' : 'No devices match the search.'}
        />
      )}

      {adopting && (
        <AdoptModal
          onClose={() => {
            setAdopting(false);
          }}
          onAdopted={(device) => {
            setAdopting(false);
            setAdded(device);
            setLoad((previous) =>
              previous.status === 'ready'
                ? { ...previous, devices: [...previous.devices, device] }
                : previous,
            );
          }}
        />
      )}

      <ToastRegion className={styles.toastCorner}>
        {added && (
          <Toast
            title="Camera added"
            dismissAfterMs={TOAST_MS}
            onDismiss={() => {
              setAdded(null);
            }}
          >
            <ToastRow icon={KIND[added.kind].icon} done>
              {added.name}
            </ToastRow>
          </Toast>
        )}
      </ToastRegion>
    </div>
  );
}
