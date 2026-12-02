import { DEVICES_CAMERA_UNDOCKED_QUERY } from '../breakpoints';
import { onPrivacyMasksChanged } from '../video/privacyMasks';
import { KeyRound, LayoutGrid, List, ListFilter, Plus } from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { useTranslation } from 'react-i18next';
import { ErrorBlock } from '../components/ErrorBlock';
import { TitleCount } from '../components/TitleCount';
import { sessionLost } from '../api/sessionLost';
import { settingDefault } from '../api/settingDefaults';
import type { Device, Health, HealthAlert } from '../api/types';
import { StatusText } from '../components/ActionLinks';
import { Button } from '../components/Button';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { EmptyState } from '../components/EmptyState';
import { LoadFailure } from '../components/LoadFailure';
import { useReconnected } from '../api/connection';
import { FilterColumn, FilterGroup } from '../components/FilterColumn';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { Select } from '../components/Select';
import { SearchField } from '../components/SearchField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Status } from '../components/Status';
import { StatusDot } from '../components/StatusDot';
import { Truncate } from '../components/Truncate';
import { Table, type TableColumn } from '../components/Table';
import { Toast, ToastRegion, ToastRow } from '../components/Toast';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { TABLET_QUERY } from '../breakpoints';
import {
  navigate,
  parseRoute,
  replaceAddress,
  setNavigationGuard,
  type NavigationGuard,
} from '../navigation';
import { LiveGridContext, type LiveGridShared } from '../video/context';
import { ConnectionSlots, sharedSessionCheck } from '../video/liveGrid';
import { AdoptModal } from './AdoptModal';
import type { ScreenProps } from './areas';
import { DEVICE_KIND, isUnreachable, statusDot, statusWord } from './deviceLook';
import {
  DEFAULT_SORT,
  EMPTY_FILTERS,
  alertsByCamera,
  applyFilters,
  cameraHealth,
  devicesHref,
  facets,
  needingLogin,
  parseDevicesPath,
  reconcile,
  sortDevices,
  statusChange,
  type DeviceFilters,
  type DevicesAddress,
} from './devices/deviceFilters';
import { AlertBadge } from './devices/AlertBadge';
import {
  DETAIL_COLUMNS,
  DeviceDetail,
  DeviceRows,
  phoneDetail,
  type DetailColumn,
} from './devices/DeviceRows';
import { DeviceOverview } from './devices/DeviceOverview';
import styles from './devices/devices.module.css';
import { describeError } from './errors';
import { statusLabel } from './format';
import { LiveTile } from './LiveTile';
import { CameraPanel } from './settings/CameraPanel';
import { useSettingsScope } from './settings/useSettingsScope';

/** What the phone's "Sort & filter" sheet sorts by: the table's sortable columns. */
const SORT_OPTIONS = [
  { value: 'name', label: 'Name' },
  { value: 'status', label: 'Status' },
  { value: 'model', label: 'Model' },
  { value: 'address', label: 'Address' },
  { value: 'lastEvent', label: 'Last event' },
  { value: 'recordingMode', label: 'Recording mode' },
  { value: 'resolution', label: 'Recording resolution' },
] as const;

/**
 * Too narrow for the camera panel to dock beside the table, even with the filters folded: the
 * docked table (700 px) would not fit beside it (`DEVICES_CAMERA_DOCK_MIN_PX`, 1390 px).
 */
export const UNDOCKED_QUERY = DEVICES_CAMERA_UNDOCKED_QUERY;
/**
 * Too narrow to dock with the filters open (rail 50 + filters 244 + 32 + panel 560 + 700 = 1586 px):
 * opening the panel here folds the filter column, and closing it unfolds the column again.
 */
export const FOLD_TO_DOCK_QUERY = '(max-width: 1585px)';

/** The list of cameras and health are read again this often while the tab shows, and on focus. */
export const DEVICES_REFRESH_MS = 10_000;

type Load =
  | { status: 'loading' }
  | { status: 'failed'; error: unknown }
  | { status: 'ready'; devices: Device[] };

/** What the filters, the view and the sort are; the open camera is the address's alone. */
type Shown = Omit<DevicesAddress, 'openId'>;

/** How long the "Camera added" toast stays unless the pointer or the focus holds it. */
const TOAST_MS = 8000;

const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

function buildColumns(
  needsLogin: ReadonlySet<string>,
  alerts: ReadonlyMap<string, HealthAlert[]>,
  layout: 'full' | 'docked' | 'phone',
  narrow = false,
) {
  const columns: TableColumn<Device>[] = [
    {
      key: 'dot',
      header: 'State',
      hideHeader: true,
      kind: 'dot',
      width: 24,
      render: (device) => <StatusDot tone={statusDot(device.status)} />,
    },
    {
      key: 'type',
      header: 'Type',
      kind: 'type',
      width: 60,
      render: (device) => (
        <>
          <Icon icon={DEVICE_KIND[device.kind].icon} />
          <span className="sr-only">{DEVICE_KIND[device.kind].label}</span>
        </>
      ),
    },
    {
      key: 'name',
      header: 'Name',
      sortable: true,
      render: (device) => <Truncate>{device.name}</Truncate>,
      // After the name, beside the row's button, not in it: a button holds no button.
      accessory: (device) => (
        <AlertBadge
          name={device.name}
          alerts={alerts.get(device.id)}
          // Beside the docked panel or on a tablet the room is short: the glyph alone, the words in its name.
          compact={layout === 'docked' || narrow}
          className={styles.alertCell}
        />
      ),
    },
    {
      key: 'status',
      header: 'Status',
      width: 108,
      sortable: true,
      render: (device) => (
        <span className={styles.statusCell}>
          <StatusText tone={statusWord(device.status)}>
            <span title={device.statusReason ?? undefined}>{statusLabel(device.status)}</span>
          </StatusText>
          {needsLogin.has(device.id) && (
            <span className={styles.loginMark} title="Needs its login">
              <Icon icon={KeyRound} size="sm" />
              <span className="sr-only">, needs its login</span>
            </span>
          )}
        </span>
      ),
    },
    {
      key: 'model',
      header: 'Model',
      width: 112,
      sortable: true,
      // The phone row's detail draws the same five cells (`DeviceDetail`).
      render: (device) => <DeviceDetail device={device} column="model" />,
    },
    {
      key: 'address',
      header: 'Address',
      width: 120,
      sortable: true,
      render: (device) => <DeviceDetail device={device} column="address" />,
    },
    {
      key: 'lastEvent',
      header: 'Last event',
      width: 120,
      sortable: true,
      render: (device) => <DeviceDetail device={device} column="lastEvent" />,
    },
    {
      key: 'recordingMode',
      header: 'Recording mode',
      width: 136,
      sortable: true,
      render: (device) => <DeviceDetail device={device} column="recordingMode" />,
    },
    {
      key: 'resolution',
      header: 'Resolution',
      fullHeader: 'Recording resolution',
      width: 104,
      sortable: true,
      render: (device) => <DeviceDetail device={device} column="resolution" />,
    },
  ];
  // Beside a docked panel the times and sizes give way (the panel shows them); on a phone the
  // table keeps the state, the name (the row's button) and the status.
  const kept =
    layout === 'phone'
      ? ['dot', 'name', 'status']
      : layout === 'docked'
        ? ['dot', 'type', 'name', 'status', 'model', 'address', 'recordingMode']
        : null;
  return kept ? columns.filter((column) => kept.includes(column.key)) : columns;
}

function toggled<Value extends string>(values: readonly Value[], value: Value): Value[] {
  return values.includes(value) ? values.filter((v) => v !== value) : [...values, value];
}

/**
 * The Devices screen: a filter column at the left (search, list or grid, groups with counts),
 * the cameras as a dense sortable table or a grid of live pictures, and a camera's side panel
 * (docked beside the table, which narrows; over the page on a phone) with its overview, actions
 * and settings. The filters, the view, the sort and the open camera are in the address. The list
 * and health are read again every ten seconds while the tab shows, without drawing unchanged
 * rows again.
 */
export function Devices({
  path = '',
  refreshMs = DEVICES_REFRESH_MS,
}: Partial<ScreenProps> & { refreshMs?: number }) {
  const api = useApi();
  const { t } = useTranslation('core');
  const phone = useMediaQuery(PHONE_QUERY);
  const tablet = useMediaQuery(TABLET_QUERY);
  // The panel docks where the docked table still fits beside it (from 1390 px, with the filters
  // folded below 1586 px). Narrower, it opens over the page, as on a phone.
  const dockable = !useMediaQuery(UNDOCKED_QUERY);
  const foldToDock = useMediaQuery(FOLD_TO_DOCK_QUERY);
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);
  const [health, setHealth] = useState<Health | null>(null);
  const [adopting, setAdopting] = useState(false);
  const [added, setAdded] = useState<Device | null>(null);
  // The camera panel's save: one toast, as in Settings (design-system/patterns/feedback.md).
  const [announcement, setAnnouncement] = useState<string | null>(null);
  const [panelDirty, setPanelDirty] = useState(0);
  const [leaving, setLeaving] = useState<string | null>(null);

  // The address is the truth for the open camera; the filters are this screen's state, written
  // to the address as they change (without a history entry), and read again when the address
  // changes under the screen (a link, Back).
  const address = useMemo(() => parseDevicesPath(path), [path]);
  const openId = address.openId;

  // The filter column folds by itself to make room for the docked panel below 1586 px (when the
  // panel opens there, or the window narrows to it with the panel open), and unfolds when that
  // need goes (the panel closes, or the window widens or narrows past the docked widths), unless
  // the person folded or unfolded it meanwhile. Only a camera that is in the list opens a panel
  // (a link to an unknown one opens none); while the list loads, the one asked for is taken to be.
  const panelCamera =
    openId !== null &&
    (load.status === 'loading' ||
      (load.status === 'ready' && load.devices.some((device) => device.id === openId)));
  const foldsForPanel = dockable && foldToDock && panelCamera;
  const [filtersOpen, setFiltersOpen] = useState(!phone && !foldsForPanel);
  const [autoFolded, setAutoFolded] = useState(!phone && foldsForPanel);
  const [seenFolds, setSeenFolds] = useState(foldsForPanel);
  if (foldsForPanel !== seenFolds) {
    setSeenFolds(foldsForPanel);
    if (foldsForPanel && filtersOpen) {
      setFiltersOpen(false);
      setAutoFolded(true);
    } else if (!foldsForPanel && autoFolded) {
      setFiltersOpen(true);
      setAutoFolded(false);
    }
  }
  const foldFilters = (open: boolean) => {
    setFiltersOpen(open);
    setAutoFolded(false);
  };
  const [shown, setShown] = useState<Shown>(() => ({
    filters: address.filters,
    view: address.view,
    sort: address.sort,
  }));
  /** The phone row's detail chosen in the sheet's Show; none follows the sort, and a new sort clears it. */
  const [chosenDetail, setChosenDetail] = useState<DetailColumn | null>(null);
  const [seenPath, setSeenPath] = useState(path);
  if (path !== seenPath) {
    setSeenPath(path);
    setShown({ filters: address.filters, view: address.view, sort: address.sort });
    // A sort that comes with the address (back, forward, a link) shows its own column again too.
    if (!same(address.sort, shown.sort)) setChosenDetail(null);
  }
  const show = (next: Partial<Shown>) => {
    const merged = { ...shown, ...next };
    setShown(merged);
    replaceAddress(devicesHref({ ...merged, openId }));
  };
  const setFilters = (next: Partial<DeviceFilters>) => {
    show({ filters: { ...shown.filters, ...next } });
  };

  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setLoad({ status: 'ready', devices });
      },
      (error: unknown) => {
        if (current) setLoad({ status: 'failed', error });
      },
    );
    return () => {
      current = false;
    };
  }, [api, attempt]);
  const retryLoad = () => {
    setLoad({ status: 'loading' });
    setAttempt((count) => count + 1);
  };

  // A reading that fails changes nothing: what is shown stays, and a lost session is told by the
  // client itself. Unchanged devices keep their objects, so their rows are not drawn again.
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  const refresh = useCallback(() => {
    api.listDevices().then(
      (next) => {
        if (!mounted.current) return;
        setLoad((last) =>
          last.status === 'ready'
            ? { status: 'ready', devices: reconcile(last.devices, next) }
            : last,
        );
      },
      () => undefined,
    );
    api.getHealth().then(
      (next) => {
        if (mounted.current) setHealth((last) => (same(last, next) ? last : next));
      },
      // Health that cannot be read again keeps what it said: the marks of the cameras that need
      // their login stay, and a recorder that is away is told by its own alert.
      () => undefined,
    );
  }, [api]);

  useEffect(() => {
    api.getHealth().then(
      (answer) => {
        if (mounted.current) setHealth(answer);
      },
      () => undefined,
    );
  }, [api]);

  useEffect(() => {
    const whenShown = () => {
      if (document.visibilityState !== 'hidden') refresh();
    };
    const timer = setInterval(whenShown, refreshMs);
    document.addEventListener('visibilitychange', whenShown);
    window.addEventListener('focus', whenShown);
    // A privacy mask just drawn in a camera's panel is shown on its card at once.
    const masksChanged = onPrivacyMasksChanged(refresh);
    return () => {
      clearInterval(timer);
      document.removeEventListener('visibilitychange', whenShown);
      window.removeEventListener('focus', whenShown);
      masksChanged();
    };
  }, [refresh, refreshMs]);
  // The box answers again after a restart: what is shown is read again (a failed first load
  // loads again through its LoadFailure, so it is not asked twice).
  const holdsDevices = load.status === 'ready';
  useReconnected(() => {
    if (holdsDevices) refresh();
  });

  // What a camera inherits, for its Settings tab: the global layer, read only here.
  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    ownPaths: [],
    inheritedValue: settingDefault,
  });

  const devices = useMemo(() => (load.status === 'ready' ? load.devices : []), [load]);
  const needsLoginKey = [...needingLogin(health)].sort().join(',');
  const needsLogin = useMemo(
    () => new Set(needsLoginKey === '' ? [] : needsLoginKey.split(',')),
    [needsLoginKey],
  );
  // The alerts that name a camera; rebuilt only when what they say changes, not on each reading.
  const alertsKey = JSON.stringify(
    (health?.alerts ?? []).flatMap((alert) =>
      alert.cameraId === null ? [] : [[alert.cameraId, alert.kind, alert.severity]],
    ),
  );
  // eslint-disable-next-line react-hooks/exhaustive-deps -- alertsKey stands for health's alerts
  const alerts = useMemo(() => alertsByCamera(health), [alertsKey]);
  const alerted = useMemo(() => new Set(alerts.keys()), [alerts]);
  const open = devices.find((device) => device.id === openId) ?? null;
  const docked = open !== null && dockable;
  // Without a chosen column the list is by name, A to Z, and the header says so.
  const sort = shown.sort ?? DEFAULT_SORT;
  const layout = phone ? 'phone' : docked ? 'docked' : 'full';
  const columns = useMemo(
    () => buildColumns(needsLogin, alerts, layout, tablet),
    [needsLogin, alerts, layout, tablet],
  );
  const rows = useMemo(
    () => sortDevices(applyFilters(devices, shown.filters, needsLogin, alerted), sort),
    [devices, shown.filters, sort, needsLogin, alerted],
  );
  const groups = facets(devices, shown.filters, needsLogin, alerted);
  const names = useMemo(
    () => new Map(devices.map((device) => [device.id, device.name])),
    [devices],
  );
  const active =
    shown.filters.status.length +
    shown.filters.model.length +
    shown.filters.mode.length +
    shown.filters.resolution.length +
    (shown.filters.needsLogin ? 1 : 0) +
    (shown.filters.alerts ? 1 : 0) +
    (shown.filters.query.trim() === '' ? 0 : 1);

  // A change of the open camera's status is said; opening another camera is not a change.
  const announce = useCallback((text: string) => {
    // The same words again get a no-break space, so the region's text changes and is said again.
    setAnnouncement((was) => (was === text ? `${text}\u00a0` : text));
  }, []);
  const removed = useRef<string | null>(null);
  const watched = useRef<{ id: string | null; device: Device | undefined; login: boolean }>({
    id: null,
    device: undefined,
    login: false,
  });
  useEffect(() => {
    if (load.status !== 'ready') return;
    const was = watched.current;
    const now = {
      id: openId,
      device: open ?? undefined,
      login: openId !== null && needsLogin.has(openId),
    };
    watched.current = now;
    if (was.id === null || was.id !== openId || removed.current === openId) return;
    const said = statusChange(was.device, now.device);
    if (said) announce(said);
    if (now.device && now.login && !was.login) {
      announce(`${now.device.name} needs its login entered again.`);
    }
  }, [load.status, open, openId, needsLogin, announce]);

  // When the panel closes, the focus returns to the camera's row (or tile); after a removal, to
  // the row that took its place, or the heading.
  const content = useRef<HTMLDivElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const lastOpen = useRef<{ device: Device; index: number } | null>(null);
  useEffect(() => {
    const was = lastOpen.current;
    if (!was || open) return;
    const targets = Array.from(
      content.current?.querySelectorAll<HTMLElement>('button[data-row-select], figcaption a') ?? [],
    );
    const own = targets.find((target) => target.textContent === was.device.name);
    const next =
      own ??
      (removed.current === was.device.id ? (targets[was.index] ?? targets.at(-1)) : undefined);
    (next ?? heading.current)?.focus();
    removed.current = null;
    lastOpen.current = null;
    // Only when the open camera changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open?.id]);
  // After the effect above: the open camera as it is now (a rename changes the row's words).
  useEffect(() => {
    if (open) lastOpen.current = { device: open, index: rows.indexOf(open) };
  });

  // Leaving the open camera with unsaved settings asks first: another row, another screen.
  const guard = useRef<NavigationGuard>({ allow: () => true, dirty: () => false });
  useEffect(() => {
    guard.current = {
      allow: (to) => {
        if (panelDirty === 0 || openId === null) return true;
        const route = parseRoute(to);
        const target = route.areaId === 'devices' ? parseDevicesPath(route.path).openId : null;
        if (target === openId) return true;
        setLeaving(to);
        return false;
      },
      dirty: () => panelDirty > 0,
    };
  });
  useEffect(() => {
    setNavigationGuard({
      allow: (to) => guard.current.allow(to),
      dirty: () => guard.current.dirty(),
    });
    return () => {
      setNavigationGuard(null);
    };
  }, []);

  const hrefOf = (id: string | null) => devicesHref({ ...shown, openId: id });
  const select = (id: string) => {
    // The open camera's row again closes the panel, as its × does (which asks when it has edits).
    if (id === openId) {
      if (panelDirty > 0) setLeaving(hrefOf(null));
      else navigate(hrefOf(null), { force: true });
      return;
    }
    navigate(hrefOf(id));
  };

  const grid = useMemo<LiveGridShared>(
    () => ({
      slots: new ConnectionSlots(),
      checkSession: sharedSessionCheck(async () => {
        const signedIn = (await api.getSession()).state === 'signedIn';
        if (!signedIn) sessionLost.raise();
        return signedIn;
      }),
      announce,
    }),
    [api, announce],
  );

  const openWizard = () => {
    setAdded(null);
    setAdopting(true);
  };
  const empty = load.status === 'ready' && devices.length === 0;
  const [sorting, setSorting] = useState(false);
  const detail = phoneDetail(sort.key, chosenDetail);

  /** The filters: a column beside the list, or (on a phone) the content of the "Sort & filter" sheet. */
  const filterColumn = (sheet: boolean) => (
    <FilterColumn
      label="Device filters"
      open={sheet || filtersOpen}
      onOpenChange={foldFilters}
      activeCount={active}
      className={styles.filters}
      sheet={sheet}
      top={
        <>
          <SearchField
            label="Search devices"
            value={shown.filters.query}
            onChange={(event) => {
              setFilters({ query: event.target.value });
            }}
          />
          <SegmentedControl
            label="View"
            options={[
              { value: 'list', label: <Icon icon={List} />, ariaLabel: 'List' },
              { value: 'grid', label: <Icon icon={LayoutGrid} />, ariaLabel: 'Grid' },
            ]}
            value={shown.view}
            onChange={(view) => {
              show({ view });
            }}
          />
        </>
      }
      footer={
        active > 0 ? (
          <Button
            variant="link"
            onClick={() => {
              setFilters(EMPTY_FILTERS);
            }}
          >
            Clear filters
          </Button>
        ) : undefined
      }
    >
      <FilterGroup
        title="Status"
        options={groups.status}
        onToggle={(value) => {
          setFilters({ status: toggled(shown.filters.status, value) });
        }}
      />
      {/* Apart from the states above: an alert comes from the health report, not the connection. */}
      <FilterGroup
        title="Warnings"
        options={[
          {
            value: 'with',
            label: 'With warnings',
            count: groups.alerts.count,
            checked: groups.alerts.checked,
          },
        ]}
        onToggle={() => {
          setFilters({ alerts: !shown.filters.alerts });
        }}
      />
      <FilterGroup
        title="Model"
        options={groups.model}
        onToggle={(value) => {
          setFilters({ model: toggled(shown.filters.model, value) });
        }}
      />
      <FilterGroup
        title="Recording mode"
        options={groups.mode}
        onToggle={(value) => {
          setFilters({ mode: toggled(shown.filters.mode, value as Device['recordingMode']) });
        }}
      />
      <FilterGroup
        title="Recording resolution"
        options={groups.resolution}
        onToggle={(value) => {
          setFilters({
            resolution: toggled(
              shown.filters.resolution,
              value as DeviceFilters['resolution'][number],
            ),
          });
        }}
      />
      <FilterGroup
        title="Login"
        options={[
          {
            value: 'needs',
            label: 'Needs its login',
            count: groups.needsLogin.count,
            checked: groups.needsLogin.checked,
          },
        ]}
        onToggle={() => {
          setFilters({ needsLogin: !shown.filters.needsLogin });
        }}
      />
    </FilterColumn>
  );

  return (
    <div className={`${styles.screen} ${docked ? styles.docked : ''}`}>
      {!empty && load.status === 'ready' && !phone && filterColumn(false)}

      <div ref={content} className={styles.content}>
        <div className={styles.toolbar}>
          <h2 ref={heading} tabIndex={-1} className={styles.title}>
            <TitleCount
              title="Cameras"
              {...(load.status === 'ready' && !empty
                ? rows.length === devices.length
                  ? { count: devices.length }
                  : { count: rows.length, of: devices.length }
                : {})}
            />
          </h2>
          <div className={styles.toolbarEnd}>
            <Button variant="primary" onClick={openWizard}>
              <Icon icon={Plus} />
              Add camera
            </Button>
          </div>
        </div>

        {phone && load.status === 'ready' && !empty && (
          <div className={styles.phoneTools}>
            <Button
              onClick={() => {
                setSorting(true);
              }}
            >
              <Icon icon={ListFilter} />
              Sort &amp; filter
              {active > 0 && <span className={styles.toolsCount}>{active}</span>}
            </Button>
          </div>
        )}

        {/* Always mounted, so that its text is a change a screen reader announces. */}
        <Status className="sr-only">{load.status === 'loading' ? null : announcement}</Status>
        {load.status === 'failed' && (
          <LoadFailure error={load.error} onRetry={retryLoad}>
            <ErrorBlock title={t('loadFailure.devices')} detail={describeError(load.error).title}>
              <Button onClick={retryLoad}>{t('loadFailure.tryAgain')}</Button>
            </ErrorBlock>
          </LoadFailure>
        )}

        {empty && (
          // An empty list is an EmptyState (README, patterns/feedback.md, Empty): one line, one way on.
          <EmptyState
            icon={DEVICE_KIND.camera.icon}
            action={{ label: 'Add a camera', onClick: openWizard }}
          >
            No cameras yet
          </EmptyState>
        )}

        {load.status === 'ready' && !empty && shown.view === 'list' && phone && (
          <>
            {rows.length === 0 ? (
              <span className={styles.noMatch}>
                No cameras match the filters.{' '}
                <Button
                  variant="link"
                  onClick={() => {
                    setFilters(EMPTY_FILTERS);
                  }}
                >
                  Clear filters
                </Button>
              </span>
            ) : (
              <DeviceRows
                devices={rows}
                endColumn={detail}
                selectedId={openId}
                needsLogin={needsLogin}
                alerts={alerts}
                onSelect={select}
              />
            )}
          </>
        )}

        {load.status === 'ready' && !empty && shown.view === 'list' && !phone && (
          <div className={styles.tableWrap}>
            <Table
              label="Devices"
              className={styles[`table-${layout}`]}
              columns={columns}
              rows={rows}
              rowKey={(device) => device.id}
              selection={{ columnKey: 'name', selectedKey: openId, onSelect: select }}
              sort={sort}
              onSort={(key) => {
                show({
                  sort:
                    sort.key === key && sort.direction === 'ascending'
                      ? { key, direction: 'descending' }
                      : { key, direction: 'ascending' },
                });
              }}
              empty={
                <span className={styles.noMatch}>
                  No cameras match the filters.{' '}
                  <Button
                    variant="link"
                    onClick={() => {
                      setFilters(EMPTY_FILTERS);
                    }}
                  >
                    Clear filters
                  </Button>
                </span>
              }
            />
          </div>
        )}

        {load.status === 'ready' && !empty && shown.view === 'grid' && (
          <LiveGridContext value={grid}>
            {rows.length === 0 ? (
              <p className={styles.noMatch}>No cameras match the filters.</p>
            ) : (
              <ul className={styles.grid} aria-label="Cameras">
                {rows.map((device, index) => {
                  const sub = device.streams.find((stream) => stream.role === 'sub');
                  const playing = sub ?? device.streams.find((stream) => stream.role === 'main');
                  return (
                    <li
                      key={device.id}
                      className={`${styles.gridItem} ${device.id === openId ? styles.selectedCard : ''}`}
                    >
                      <LiveTile
                        deviceId={device.id}
                        name={device.name}
                        stream={playing?.role ?? 'sub'}
                        codec={playing?.codec}
                        frameRate={playing?.frameRate}
                        offline={isUnreachable(device.status)}
                        privacyMasks={device.privacyMasks ?? []}
                        order={index}
                        href={hrefOf(device.id)}
                        linkTitle={`Details of ${device.name}`}
                        // The panel plays this camera: the card lets go of its stream meanwhile.
                        held={device.id === openId}
                      />
                      {/* After the tile in the order of the page, over its corner on the screen. */}
                      <AlertBadge
                        name={device.name}
                        alerts={alerts.get(device.id)}
                        className={styles.gridAlert}
                      />
                    </li>
                  );
                })}
              </ul>
            )}
          </LiveGridContext>
        )}
      </div>

      {open && (
        <CameraPanel
          key={open.id}
          device={open}
          names={names}
          global={global}
          modal={!dockable}
          // The panel's Save shows it and its status says it (README rule 23): no toast.
          onSaved={refresh}
          onDirty={setPanelDirty}
          onClose={() => {
            // The panel asked already when it held unsaved changes.
            navigate(hrefOf(null), { force: true });
          }}
          overview={
            <DeviceOverview
              device={open}
              health={cameraHealth(health, open.id)}
              announce={announce}
              onRenamed={(renamed) => {
                setLoad((last) =>
                  last.status === 'ready'
                    ? {
                        status: 'ready',
                        devices: last.devices.map((device) =>
                          device.id === renamed.id ? renamed : device,
                        ),
                      }
                    : last,
                );
              }}
              onLoginReplaced={refresh}
              onCertificateTrusted={(trusted) => {
                setLoad((last) =>
                  last.status === 'ready'
                    ? {
                        status: 'ready',
                        devices: last.devices.map((device) =>
                          device.id === trusted.id ? trusted : device,
                        ),
                      }
                    : last,
                );
                // The alert goes with it: health is read again.
                refresh();
              }}
              onRemoved={() => {
                removed.current = open.id;
                announce(
                  `${open.name} was removed. Its footage is kept until retention removes it.`,
                );
                setLoad((last) =>
                  last.status === 'ready'
                    ? {
                        status: 'ready',
                        devices: last.devices.filter((device) => device.id !== open.id),
                      }
                    : last,
                );
                navigate(hrefOf(null), { force: true });
              }}
            />
          }
        />
      )}

      {sorting && phone && (
        <Modal
          title="Sort & filter"
          onClose={() => {
            setSorting(false);
          }}
        >
          <div className={styles.sortSheet}>
            <Select
              label="Sort by"
              options={SORT_OPTIONS}
              value={sort.key}
              onChange={(event) => {
                // A new sort shows its own column again at each row's end.
                setChosenDetail(null);
                show({ sort: { key: event.target.value, direction: sort.direction } });
              }}
            />
            <SegmentedControl
              label="Order"
              fill
              options={[
                { value: 'ascending', label: 'Ascending' },
                { value: 'descending', label: 'Descending' },
              ]}
              value={sort.direction}
              onChange={(direction) => {
                show({ sort: { key: sort.key, direction } });
              }}
            />
            {/* What a list row ends with; the grid's tiles end with nothing. */}
            {shown.view === 'list' && (
              <Select
                label="Show"
                options={DETAIL_COLUMNS}
                value={detail}
                onChange={(event) => {
                  const picked = DETAIL_COLUMNS.find(
                    (column) => column.value === event.target.value,
                  );
                  if (picked) setChosenDetail(picked.value);
                }}
              />
            )}
            {filterColumn(true)}
          </div>
          <ModalActions>
            <Button
              variant="primary"
              block
              onClick={() => {
                setSorting(false);
              }}
            >
              Show {rows.length === 1 ? '1 camera' : `${rows.length} cameras`}
            </Button>
          </ModalActions>
        </Modal>
      )}

      {adopting && (
        <AdoptModal
          onClose={() => {
            setAdopting(false);
          }}
          onAdoptedMany={(devices) => {
            // The window stays open: cameras that failed may be tried again from it.
            const last = devices[devices.length - 1];
            if (last) setAdded(last);
            setLoad((previous) =>
              previous.status === 'ready'
                ? {
                    ...previous,
                    devices: [
                      ...previous.devices,
                      ...devices.filter(
                        (one) => !previous.devices.some((known) => known.id === one.id),
                      ),
                    ],
                  }
                : previous,
            );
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

      {leaving !== null && (
        <ConfirmDialog
          title={`Discard changes to ${open?.name ?? 'this camera'}?`}
          confirmLabel="Discard changes"
          destructive
          onCancel={() => {
            setLeaving(null);
          }}
          onConfirm={() => {
            const to = leaving;
            setLeaving(null);
            navigate(to, { force: true });
          }}
        >
          {panelDirty === 1
            ? 'The unsaved change to this camera is lost.'
            : `The ${panelDirty} unsaved changes to this camera are lost.`}
        </ConfirmDialog>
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
            <ToastRow icon={DEVICE_KIND[added.kind].icon} done>
              {added.name}
            </ToastRow>
          </Toast>
        )}
      </ToastRegion>
    </div>
  );
}
