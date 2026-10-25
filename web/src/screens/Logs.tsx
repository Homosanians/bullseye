import { Camera, ListFilter, Link2, Server, User, type LucideIcon } from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import {
  AUDIT_ACTIONS,
  EVENT_SEVERITIES,
  type AuditEntryModel,
  type AuditQuery,
  type BoxEventModel,
  type Device,
  type EventKind,
  type EventQuery,
  type EventSeverity,
} from '../api/types';
import { Badge } from '../components/Badge';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { FilterColumn, FilterGroup, type FilterOption } from '../components/FilterColumn';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { SearchField } from '../components/SearchField';
import { Select } from '../components/Select';
import { Severity } from '../components/Severity';
import { Status } from '../components/Status';
import { Table, type TableColumn } from '../components/Table';
import { TabPanel, Tabs } from '../components/Tabs';
import { TextInput } from '../components/TextInput';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { EventGlyph, SourceGlyph } from '../events/EventGlyph';
import { CAMERA_STATUS_GROUP, classOf, classesOf, groupWords } from '../events/eventGroups';
import { isMarkSource, kindLook } from '../events/eventKinds';
import { navigate, replaceAddress } from '../navigation';
import type { ScreenProps } from './areas';
import { describeError } from './errors';
import { readAddress, writeAddress } from './logsAddress';
import {
  AUDIT_ACTION_LABEL,
  SEVERITY_LABEL,
  SEVERITY_LEVEL,
  actionLabel,
  eventTitle,
  formatWhen,
  kindKey,
  kindLabel,
  sourceLabel,
} from './logLabels';
import { PAGE_SIZE, useEventStream, useScannedList } from './logsData';
import styles from './screens.module.css';

type Tab = 'events' | 'audit';
type Range = 'any' | 'today' | 'day' | 'week' | 'custom';

interface Filters {
  search: string;
  severities: readonly EventSeverity[];
  /** The sources chosen (the Source filter); none is every source. */
  sources: readonly string[];
  /** `source|kind` keys: a kind is always chosen under its own source. */
  kinds: readonly string[];
  actions: readonly string[];
  outcomes: readonly string[];
  cameras: readonly string[];
  range: Range;
  /** `datetime-local` values of a custom range. */
  from: string;
  to: string;
}

const NO_FILTERS: Filters = {
  search: '',
  severities: [],
  sources: [],
  kinds: [],
  actions: [],
  outcomes: [],
  cameras: [],
  range: 'any',
  from: '',
  to: '',
};

const RANGE_OPTIONS = [
  { value: 'any', label: 'Any time' },
  { value: 'today', label: 'Today' },
  { value: 'day', label: 'Last 24 hours' },
  { value: 'week', label: 'Last 7 days' },
  { value: 'custom', label: 'Custom range' },
];

const OUTCOMES = [
  { value: 'done', label: 'Done' },
  { value: 'refused', label: 'Refused' },
] as const;

const HOUR_MS = 3_600_000;

const toggled = <Value,>(list: readonly Value[], value: Value): Value[] =>
  list.includes(value) ? list.filter((item) => item !== value) : [...list, value];

/** The ISO bounds of the chosen time, read at the moment of asking so "Last 24 hours" is true then. */
function bounds(filters: Filters, now: number): { from?: string; to?: string } {
  switch (filters.range) {
    case 'today': {
      const start = new Date(now);
      start.setHours(0, 0, 0, 0);
      return { from: start.toISOString() };
    }
    case 'day':
      return { from: new Date(now - 24 * HOUR_MS).toISOString() };
    case 'week':
      return { from: new Date(now - 7 * 24 * HOUR_MS).toISOString() };
    case 'custom': {
      const from = Date.parse(filters.from);
      const to = Date.parse(filters.to);
      return {
        ...(Number.isNaN(from) ? {} : { from: new Date(from).toISOString() }),
        ...(Number.isNaN(to) ? {} : { to: new Date(to).toISOString() }),
      };
    }
    default:
      return {};
  }
}

/** The one value of a list when it holds exactly one: the server filters by a single value. */
const only = <Value,>(list: readonly Value[]): Value | undefined =>
  list.length === 1 ? list[0] : undefined;

function eventQuery(filters: Filters, now: number): EventQuery {
  const sources = new Set(
    filters.sources.length > 0
      ? filters.sources
      : filters.kinds.map((key) => key.split('|')[0] ?? ''),
  );
  const kind = only(filters.kinds)?.split('|')[1];
  const source = only([...sources]);
  const camera = only(filters.cameras);
  return {
    limit: PAGE_SIZE,
    ...bounds(filters, now),
    ...(source ? { source } : {}),
    ...(kind ? { kind } : {}),
    ...(camera ? { camera } : {}),
  };
}

function auditQuery(filters: Filters, now: number): AuditQuery {
  const action = only(filters.actions);
  const outcome = only(filters.outcomes);
  const camera = only(filters.cameras);
  return {
    limit: PAGE_SIZE,
    ...bounds(filters, now),
    ...(action ? { action } : {}),
    ...(outcome ? { outcome } : {}),
    ...(camera ? { camera } : {}),
  };
}

const includes = (text: string, search: string) =>
  search === '' || text.toLowerCase().includes(search.toLowerCase());

/** Everything the server cannot filter by (several values, severity, words) is applied here too. */
/** Whether a streamed event's start is inside the chosen time; the list's own request holds the bounds. */
function eventInRange(event: BoxEventModel, filters: Filters): boolean {
  const { from, to } = bounds(filters, Date.now());
  const start = Date.parse(event.start);
  return (
    (from === undefined || start >= Date.parse(from)) &&
    (to === undefined || start <= Date.parse(to))
  );
}

function eventKept(
  event: BoxEventModel,
  filters: Filters,
  cameraName: (id: string | null) => string,
): boolean {
  return (
    (filters.severities.length === 0 || filters.severities.includes(event.severity)) &&
    (filters.sources.length === 0 || filters.sources.includes(event.source)) &&
    (filters.kinds.length === 0 || filters.kinds.includes(kindKey(event.source, event.kind))) &&
    (filters.cameras.length === 0 ||
      (event.cameraId !== null && filters.cameras.includes(event.cameraId))) &&
    includes(
      `${eventTitle(event)} ${event.message} ${cameraName(event.cameraId)} ${sourceLabel(event.source)}`,
      filters.search,
    )
  );
}

function auditKept(
  entry: AuditEntryModel,
  filters: Filters,
  cameraName: (id: string | null) => string,
): boolean {
  return (
    (filters.actions.length === 0 || filters.actions.includes(entry.action)) &&
    (filters.outcomes.length === 0 || filters.outcomes.includes(entry.outcome)) &&
    (filters.cameras.length === 0 ||
      (entry.cameraId !== null && filters.cameras.includes(entry.cameraId))) &&
    includes(
      `${actionLabel(entry.action)} ${entry.description} ${entry.actorName ?? ''} ${cameraName(entry.cameraId)}`,
      filters.search,
    )
  );
}

function Glyph({ icon, word }: { icon: LucideIcon; word: string }) {
  return (
    <span className={styles.logGlyph}>
      <Icon icon={icon} />
      <span className="sr-only">{word}</span>
    </span>
  );
}

const eventGlyph = (event: BoxEventModel) =>
  event.cameraId === null ? (
    <Glyph icon={Server} word="System" />
  ) : (
    <Glyph icon={Camera} word="Camera" />
  );

function auditGlyph(entry: AuditEntryModel) {
  if (entry.actorKind === 'user') return <Glyph icon={User} word="User" />;
  if (entry.actorKind === 'share') return <Glyph icon={Link2} word="Share link" />;
  return <Glyph icon={Server} word="System" />;
}

function actorName(entry: AuditEntryModel): string {
  if (entry.actorName) return entry.actorName;
  return entry.actorKind === 'share' ? 'Share link' : 'System';
}

/** The source of an event, in its own cell; a camera source has its fill (outlined or filled) beside it. */
function SourceCell({ event, status }: { event: BoxEventModel; status: boolean }) {
  const { source } = event;
  // A camera's status report says so: it is not one of its alarms, and it draws no mark.
  if (status && isMarkSource(source)) {
    return (
      <span className={styles.logName}>
        <span>{groupWords(CAMERA_STATUS_GROUP)}</span>
      </span>
    );
  }
  const camera = isMarkSource(source);
  return (
    <span
      className={styles.logName}
      title={
        camera ? (kindLook(source, '').filled ? 'Drawn filled' : 'Drawn as outlines') : undefined
      }
    >
      {camera && <SourceGlyph source={source} />}
      <span>{sourceLabel(source)}</span>
    </span>
  );
}

/** The kind of an event, in its own cell, with its glyph for a camera alarm. */
function KindCell({ event, status }: { event: BoxEventModel; status: boolean }) {
  return (
    <span className={styles.logName}>
      {isMarkSource(event.source) && !status && (
        <EventGlyph look={kindLook(event.source, event.kind)} />
      )}
      <span>{eventTitle(event)}</span>
      {event.end === null && <Badge variant="subtle">Ongoing</Badge>}
    </span>
  );
}

function SeverityCell({ severity }: { severity: EventSeverity }) {
  return (
    <span className={styles.logSeverity}>
      <Severity level={SEVERITY_LEVEL[severity]} label={SEVERITY_LABEL[severity]} />
      <span>{SEVERITY_LABEL[severity]}</span>
    </span>
  );
}

/** The log screens are for administrators; the server refuses everyone else too. */
export function Logs(props: ScreenProps) {
  const { isAdmin } = usePermissions();
  if (!isAdmin) {
    return (
      <section aria-label="Logs" className={styles.page}>
        <Callout tone="warning">The logs are for administrators.</Callout>
      </section>
    );
  }
  return <LogsView {...props} />;
}

function LogsView({ path }: ScreenProps) {
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const tab: Tab = path.split(/[/?]/)[0] === 'audit' ? 'audit' : 'events';
  const idBase = 'logs';

  // The source, kind and camera filters start from the address, and are kept in it.
  const [filters, setFilters] = useState<Filters>(() => ({ ...NO_FILTERS, ...readAddress(path) }));
  const addressKey = writeAddress(tab, filters);
  const addressSeen = useRef(addressKey);
  useEffect(() => {
    if (addressSeen.current === addressKey) return;
    addressSeen.current = addressKey;
    replaceAddress(addressKey);
  }, [addressKey]);
  // Typing in the search asks the server once the typing pauses.
  const [searchText, setSearchText] = useState('');
  const [open, setOpen] = useState(true);
  const [sheet, setSheet] = useState(false);
  const [cameraSearch, setCameraSearch] = useState('');
  const [now, setNow] = useState(() => Date.now());
  const [fresh, setFresh] = useState<string | null>(null);
  const [announcement, setAnnouncement] = useState<string | null>(null);

  useEffect(() => {
    const timer = setInterval(() => {
      setNow(Date.now());
    }, 60_000);
    return () => {
      clearInterval(timer);
    };
  }, []);
  useEffect(() => {
    const timer = setTimeout(() => {
      setFilters((last) => (last.search === searchText ? last : { ...last, search: searchText }));
    }, 300);
    return () => {
      clearTimeout(timer);
    };
  }, [searchText]);

  const [devices, setDevices] = useState<Device[]>([]);
  const [kinds, setKinds] = useState<EventKind[]>([]);
  const classes = useMemo(() => classesOf(kinds), [kinds]);
  const isStatus = useCallback(
    (event: Pick<BoxEventModel, 'source' | 'kind'>) =>
      classOf(classes, event.source, event.kind) === 'status',
    [classes],
  );
  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (list) => {
        if (current) setDevices(list);
      },
      () => undefined,
    );
    api.listEventKinds().then(
      (list) => {
        if (current) setKinds(list);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);

  const cameraNames = useMemo(
    () => new Map(devices.map((device) => [device.id, device.name])),
    [devices],
  );
  const cameraName = (id: string | null) => (id === null ? '' : (cameraNames.get(id) ?? id));

  // A load asks the server with what it can filter by and keeps what it cannot; both are in the key.
  const filterKey = JSON.stringify(filters);
  const events = useScannedList<BoxEventModel>(
    tab === 'events',
    `events:${filterKey}`,
    (before) =>
      api.listEventsPage({ ...eventQuery(filters, Date.now()), ...(before ? { before } : {}) }),
    (event) => eventKept(event, filters, cameraName),
  );
  const audit = useScannedList<AuditEntryModel>(
    tab === 'audit',
    `audit:${filterKey}`,
    (before) =>
      api
        .listAudit({ ...auditQuery(filters, Date.now()), ...(before ? { before } : {}) })
        .then((items) => ({ items })),
    (entry) => auditKept(entry, filters, cameraName),
  );

  const freshTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  // New events are announced together, as a count, once they stop coming for a moment.
  const announceTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const arrived = useRef(0);
  useEffect(
    () => () => {
      if (freshTimer.current !== null) clearTimeout(freshTimer.current);
      if (announceTimer.current !== null) clearTimeout(announceTimer.current);
    },
    [],
  );
  useEventStream(
    tab === 'events',
    api.eventsSocketUrl(),
    (event) => {
      if (!eventKept(event, filters, cameraName) || !eventInRange(event, filters)) return;
      events.put(event);
      setFresh(event.id);
      if (freshTimer.current !== null) clearTimeout(freshTimer.current);
      freshTimer.current = setTimeout(() => {
        setFresh(null);
      }, 3000);
      arrived.current += 1;
      if (announceTimer.current !== null) clearTimeout(announceTimer.current);
      announceTimer.current = setTimeout(() => {
        const count = arrived.current;
        arrived.current = 0;
        setAnnouncement(count === 1 ? '1 new event' : `${count} new events`);
      }, 1000);
    },
    events.refresh,
  );

  const list = tab === 'events' ? events : audit;
  const rows =
    list.state.status === 'ready' ? (list.state.rows as (BoxEventModel | AuditEntryModel)[]) : [];

  // ----- The filter column -----

  const loadedEvents = events.state.status === 'ready' ? events.state.rows : [];
  const loadedAudit = audit.state.status === 'ready' ? audit.state.rows : [];

  const cameraCounts = new Map<string, number>();
  for (const row of tab === 'events' ? loadedEvents : loadedAudit) {
    if (row.cameraId !== null)
      cameraCounts.set(row.cameraId, (cameraCounts.get(row.cameraId) ?? 0) + 1);
  }
  const cameraIds = [
    ...new Set([...devices.map((device) => device.id), ...cameraCounts.keys(), ...filters.cameras]),
  ];
  const cameraOptions: FilterOption[] = cameraIds
    .map((id) => ({
      value: id,
      label: cameraName(id),
      count: cameraCounts.get(id) ?? 0,
      checked: filters.cameras.includes(id),
    }))
    .filter((option) => includes(option.label, cameraSearch) || option.checked)
    .sort((a, b) => a.label.localeCompare(b.label));

  const severityCounts = new Map<string, number>();
  const kindCounts = new Map<string, number>();
  for (const event of loadedEvents) {
    severityCounts.set(event.severity, (severityCounts.get(event.severity) ?? 0) + 1);
    const key = kindKey(event.source, event.kind);
    kindCounts.set(key, (kindCounts.get(key) ?? 0) + 1);
  }
  const sourceCounts = new Map<string, number>();
  for (const event of loadedEvents) {
    sourceCounts.set(event.source, (sourceCounts.get(event.source) ?? 0) + 1);
  }
  const sources = [
    ...new Set([
      ...kinds.map((kind) => kind.source),
      ...filters.sources,
      ...filters.kinds.map((key) => key.split('|')[0] ?? ''),
    ]),
  ];

  const actionCounts = new Map<string, number>();
  const outcomeCounts = new Map<string, number>();
  for (const entry of loadedAudit) {
    actionCounts.set(entry.action, (actionCounts.get(entry.action) ?? 0) + 1);
    outcomeCounts.set(entry.outcome, (outcomeCounts.get(entry.outcome) ?? 0) + 1);
  }
  const allActions: readonly string[] = AUDIT_ACTIONS;
  const everyActionChosen = allActions.every((action) => filters.actions.includes(action));

  const activeCount =
    (filters.search === '' ? 0 : 1) +
    (tab === 'events'
      ? (filters.severities.length > 0 ? 1 : 0) +
        (filters.sources.length > 0 ? 1 : 0) +
        (filters.kinds.length > 0 ? 1 : 0)
      : (filters.actions.length > 0 ? 1 : 0) + (filters.outcomes.length > 0 ? 1 : 0)) +
    (filters.cameras.length > 0 ? 1 : 0) +
    (filters.range === 'any' ? 0 : 1);

  const clearFilters = () => {
    setSearchText('');
    setFilters(NO_FILTERS);
  };

  const searchField = (
    <SearchField
      label="Search the log"
      placeholder="Search"
      value={searchText}
      onChange={(event) => {
        setSearchText(event.target.value);
      }}
    />
  );

  const filterColumn = (inSheet: boolean) => (
    <FilterColumn
      label="Log filters"
      open={inSheet || open}
      onOpenChange={setOpen}
      sheet={inSheet}
      activeCount={activeCount}
      top={inSheet || phone ? undefined : searchField}
      footer={
        activeCount > 0 ? (
          <Button variant="link" onClick={clearFilters}>
            Clear filters
          </Button>
        ) : undefined
      }
    >
      {tab === 'events' && (
        <>
          <FilterGroup
            title="Severity"
            options={EVENT_SEVERITIES.map((severity) => ({
              value: severity,
              label: SEVERITY_LABEL[severity],
              count: severityCounts.get(severity) ?? 0,
              checked: filters.severities.includes(severity),
            }))}
            onToggle={(value) => {
              setFilters((last) => ({
                ...last,
                severities: toggled(last.severities, value as EventSeverity),
              }));
            }}
          />
          <FilterGroup
            title="Source"
            options={sources.map((source) => ({
              value: source,
              label: sourceLabel(source),
              count: sourceCounts.get(source) ?? 0,
              checked: filters.sources.includes(source),
            }))}
            onToggle={(value) => {
              setFilters((last) => ({ ...last, sources: toggled(last.sources, value) }));
            }}
          />
          {/* One kind group per source: kinds are never merged across sources. A camera's status
              reports are a group of their own, folded, after its alarms. */}
          {sources
            .filter((source) => filters.sources.length === 0 || filters.sources.includes(source))
            .flatMap((source) => {
              const own = kinds.filter((kind) => kind.source === source);
              const status = isMarkSource(source) ? own.filter(isStatus) : [];
              const rest = own.filter((kind) => !status.includes(kind));
              const option = (kind: EventKind) => ({
                value: kindKey(source, kind.kind),
                label: kindLabel(kind.kind),
                count: kindCounts.get(kindKey(source, kind.kind)) ?? 0,
                checked: filters.kinds.includes(kindKey(source, kind.kind)),
              });
              const onToggle = (value: string) => {
                setFilters((last) => ({ ...last, kinds: toggled(last.kinds, value) }));
              };
              return [
                <FilterGroup
                  key={source}
                  title={`Kind: ${sourceLabel(source)}`}
                  options={rest.map(option)}
                  onToggle={onToggle}
                />,
                ...(status.length > 0
                  ? [
                      <FilterGroup
                        key={`${source}:status`}
                        title={`Kind: ${groupWords(CAMERA_STATUS_GROUP)}`}
                        defaultOpen={status.some((kind) =>
                          filters.kinds.includes(kindKey(source, kind.kind)),
                        )}
                        options={status.map(option)}
                        onToggle={onToggle}
                      />,
                    ]
                  : []),
              ];
            })}
        </>
      )}
      {tab === 'audit' && (
        <>
          <FilterGroup
            title="Action"
            options={AUDIT_ACTIONS.map((action) => ({
              value: action,
              label: AUDIT_ACTION_LABEL[action],
              count: actionCounts.get(action) ?? 0,
              checked: filters.actions.includes(action),
            }))}
            onToggle={(value) => {
              setFilters((last) => ({ ...last, actions: toggled(last.actions, value) }));
            }}
          />
          <Button
            variant="link"
            className={styles.logTouch}
            onClick={() => {
              setFilters((last) => ({
                ...last,
                actions: everyActionChosen ? [] : [...AUDIT_ACTIONS],
              }));
            }}
          >
            {everyActionChosen ? 'Clear actions' : 'Select all actions'}
          </Button>
          <FilterGroup
            title="Outcome"
            options={OUTCOMES.map((outcome) => ({
              value: outcome.value,
              label: outcome.label,
              count: outcomeCounts.get(outcome.value) ?? 0,
              checked: filters.outcomes.includes(outcome.value),
            }))}
            onToggle={(value) => {
              setFilters((last) => ({ ...last, outcomes: toggled(last.outcomes, value) }));
            }}
          />
        </>
      )}
      <div className={styles.logCameras}>
        <SearchField
          label="Search cameras"
          placeholder="Search cameras"
          value={cameraSearch}
          onChange={(event) => {
            setCameraSearch(event.target.value);
          }}
        />
        <FilterGroup
          title="Cameras"
          options={cameraOptions}
          empty="No cameras"
          onToggle={(value) => {
            setFilters((last) => ({ ...last, cameras: toggled(last.cameras, value) }));
          }}
        />
      </div>
      <div className={styles.logTime}>
        <Select
          label="Time"
          options={RANGE_OPTIONS}
          value={filters.range}
          onChange={(event) => {
            setFilters((last) => ({ ...last, range: event.target.value as Range }));
          }}
        />
        {filters.range === 'custom' && (
          <>
            <TextInput
              label="From"
              type="datetime-local"
              value={filters.from}
              onChange={(event) => {
                setFilters((last) => ({ ...last, from: event.target.value }));
              }}
            />
            <TextInput
              label="To"
              type="datetime-local"
              value={filters.to}
              onChange={(event) => {
                setFilters((last) => ({ ...last, to: event.target.value }));
              }}
            />
          </>
        )}
      </div>
    </FilterColumn>
  );

  // ----- The list -----

  const eventColumns = useMemo<TableColumn<BoxEventModel>[]>(
    () => [
      {
        key: 'type',
        header: 'Type',
        hideHeader: true,
        kind: 'type',
        width: 60,
        render: eventGlyph,
      },
      {
        key: 'source',
        header: 'Source',
        width: 170,
        render: (event) => <SourceCell event={event} status={isStatus(event)} />,
      },
      {
        key: 'kind',
        header: 'Kind',
        width: 220,
        render: (event) => <KindCell event={event} status={isStatus(event)} />,
      },
      {
        key: 'description',
        header: 'Description',
        render: (event) => <span>{event.message}</span>,
      },
      {
        key: 'severity',
        header: 'Severity',
        width: 140,
        render: (event) => <SeverityCell severity={event.severity} />,
      },
      {
        key: 'when',
        header: 'Date and time',
        width: 200,
        render: (event) => (
          <time dateTime={event.start} className={event.id === fresh ? styles.logFresh : undefined}>
            {formatWhen(event.start, now)}
          </time>
        ),
      },
    ],
    [fresh, now, isStatus],
  );

  const auditColumns = useMemo<TableColumn<AuditEntryModel>[]>(
    () => [
      {
        key: 'type',
        header: 'Type',
        hideHeader: true,
        kind: 'type',
        width: 60,
        render: auditGlyph,
      },
      {
        key: 'action',
        header: 'Action',
        width: 240,
        render: (entry) => (
          <span className={styles.logName}>
            <span>{actionLabel(entry.action)}</span>
            {entry.outcome === 'refused' && <Badge variant="subtle">Refused</Badge>}
          </span>
        ),
      },
      { key: 'who', header: 'Who', width: 140, render: (entry) => <span>{actorName(entry)}</span> },
      {
        key: 'description',
        header: 'Description',
        render: (entry) => (
          <span>
            {entry.description}
            {entry.count > 1 && <span className={styles.logSource}> ({entry.count} times)</span>}
          </span>
        ),
      },
      {
        key: 'when',
        header: 'Date and time',
        width: 200,
        render: (entry) => <time dateTime={entry.at}>{formatWhen(entry.at, now)}</time>,
      },
    ],
    [now],
  );

  const emptyText =
    activeCount > 0
      ? tab === 'events'
        ? 'No events match the filters.'
        : 'No audit entries match the filters.'
      : tab === 'events'
        ? 'No events yet.'
        : 'No audit entries yet.';

  const label = tab === 'events' ? 'Events' : 'Audit log';

  const phoneList = (
    <ul aria-label={label} className={styles.logCards}>
      {tab === 'events'
        ? (rows as BoxEventModel[]).map((event) => (
            <li key={event.id} className={styles.logCard}>
              <span className={styles.logCardHead}>
                {eventGlyph(event)}
                <KindCell event={event} status={isStatus(event)} />
                <span className={styles.logSource}>
                  <SourceCell event={event} status={isStatus(event)} />
                </span>
              </span>
              <span className={styles.logCardText}>{event.message}</span>
              <span className={styles.logCardMeta}>
                <SeverityCell severity={event.severity} />
                <time
                  dateTime={event.start}
                  className={event.id === fresh ? styles.logFresh : undefined}
                >
                  {formatWhen(event.start, now)}
                </time>
              </span>
            </li>
          ))
        : (rows as AuditEntryModel[]).map((entry) => (
            <li key={entry.id} className={styles.logCard}>
              <span className={styles.logCardHead}>
                {auditGlyph(entry)}
                <span className={styles.logName}>
                  <span>{actionLabel(entry.action)}</span>
                  {entry.outcome === 'refused' && <Badge variant="subtle">Refused</Badge>}
                </span>
              </span>
              <span className={styles.logCardText}>
                {entry.description}
                {entry.count > 1 && ` (${entry.count} times)`}
              </span>
              <span className={styles.logCardMeta}>
                <span>{actorName(entry)}</span>
                <time dateTime={entry.at}>{formatWhen(entry.at, now)}</time>
              </span>
            </li>
          ))}
    </ul>
  );

  const status = list.state.status;
  const body = (
    <>
      {status === 'loading' && <p className={styles.message}>Loading {label.toLowerCase()}…</p>}
      {list.state.status === 'failed' && (
        <div role="alert" className={`${styles.message} ${styles.messageError}`}>
          <span>
            The {label.toLowerCase()} could not be loaded. {describeError(list.state.error).title}.
          </span>
          <Button onClick={list.retry}>Try again</Button>
        </div>
      )}
      {status === 'ready' &&
        rows.length === 0 &&
        (phone ? <p className={styles.message}>{emptyText}</p> : null)}
      {status === 'ready' &&
        (phone ? (
          rows.length > 0 && phoneList
        ) : tab === 'events' ? (
          <Table
            label={label}
            columns={eventColumns}
            rows={rows as BoxEventModel[]}
            rowKey={(event) => event.id}
            empty={<span className={styles.message}>{emptyText}</span>}
            className={styles.logTable}
          />
        ) : (
          <Table
            label={label}
            columns={auditColumns}
            rows={rows as AuditEntryModel[]}
            rowKey={(entry) => entry.id}
            empty={<span className={styles.message}>{emptyText}</span>}
            className={styles.logTable}
          />
        ))}
      {list.state.status === 'ready' && list.state.cursor !== null && (
        <div className={styles.logMore}>
          {list.moreError !== null && (
            <div role="alert" className={`${styles.message} ${styles.messageError}`}>
              <span>More could not be loaded. {describeError(list.moreError).title}.</span>
            </div>
          )}
          <Button className={styles.logTouch} onClick={list.more} disabled={list.loadingMore}>
            {list.loadingMore ? 'Loading…' : list.moreError !== null ? 'Try again' : 'Load more'}
          </Button>
        </div>
      )}
    </>
  );

  return (
    <section aria-label="Logs" className={styles.logScreen}>
      {!phone && filterColumn(false)}
      <div className={styles.logContent}>
        <div className={styles.logToolbar}>
          <Tabs<Tab>
            label="Log"
            idBase={idBase}
            tabs={[
              { value: 'events', label: 'Events' },
              { value: 'audit', label: 'Audit' },
            ]}
            value={tab}
            onChange={(next) => {
              navigate(next === 'audit' ? '#/logs/audit' : '#/logs');
            }}
            className={styles.logTabs}
          />
          {phone && (
            <div className={styles.logPhoneTools}>
              {searchField}
              <Button
                className={styles.logFilterButton}
                onClick={() => {
                  setSheet(true);
                }}
              >
                <Icon icon={ListFilter} />
                Filters
                {activeCount > 0 && <span className={styles.logFilterCount}>{activeCount}</span>}
              </Button>
            </div>
          )}
        </div>
        <Status className="sr-only">{announcement}</Status>
        <TabPanel idBase={idBase} value={tab}>
          {body}
        </TabPanel>
      </div>
      {sheet && phone && (
        <Modal
          title="Filters"
          onClose={() => {
            setSheet(false);
          }}
        >
          <div className={styles.logSheet}>{filterColumn(true)}</div>
          <ModalActions>
            <Button
              variant="primary"
              block
              onClick={() => {
                setSheet(false);
              }}
            >
              Show {rows.length === 1 ? '1 row' : `${rows.length} rows`}
            </Button>
          </ModalActions>
        </Modal>
      )}
    </section>
  );
}
