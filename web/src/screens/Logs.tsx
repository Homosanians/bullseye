import {
  Camera,
  KeyRound,
  ListFilter,
  Link2,
  Puzzle,
  Server,
  User,
  type LucideIcon,
} from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import {
  AUDIT_ACTIONS,
  EVENT_SEVERITIES,
  type AccessToken,
  type AuditEntryModel,
  type AuditQuery,
  type BoxEventModel,
  type Device,
  type EventQuery,
  type EventSeverity,
  type UserSummary,
} from '../api/types';
import { Badge } from '../components/Badge';
import { Button } from '../components/Button';
import { CheckboxTree, type CheckboxTreeItem } from '../components/CheckboxTree';
import { Collapsible } from '../components/Collapsible';
import { Group } from '../components/Grouping';
import { Callout } from '../components/Callout';
import {
  CameraFilterGroup,
  type CameraFilterCamera,
  FilterColumn,
  FilterGroup,
} from '../components/FilterColumn';
import { cx } from '../components/cx';
import { EmptyState } from '../components/EmptyState';
import { Icon } from '../components/Icon';
import { Modal, ModalActions } from '../components/Modal';
import { SearchField } from '../components/SearchField';
import { Select } from '../components/Select';
import { Severity } from '../components/Severity';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Status } from '../components/Status';
import { Truncate } from '../components/Truncate';
import { Table, type TableColumn } from '../components/Table';
import { TabPanel, Tabs } from '../components/Tabs';
import { TextInput } from '../components/TextInput';
import { DESKTOP_QUERY } from '../breakpoints';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { EventGlyph, SourceGlyph } from '../events/EventGlyph';
import {
  CAMERA_GROUP,
  CAMERA_STATUS_GROUP,
  SERVER_GROUP,
  sourceDrawn,
  compareGroups,
  compareKinds,
  groupOfKind,
  groupStartsOpen,
  groupWords,
  isCameraStatus,
  kindLabelsInGroup,
} from '../events/eventWords';
import { useLiveEventQuery } from '../events/liveEvents';
import { useEventKinds } from '../events/useKindClasses';
import { isDrawnSource, kindLook } from '../events/eventKinds';
import { navigate, replaceAddress } from '../navigation';
import type { ScreenProps } from './areas';
import { describeError } from './errors';
import { LoadFailure } from '../components/LoadFailure';
import { readAddress, writeAddress } from './logsAddress';
import { groupItemId, kindItemId, logsSelectionChange, logsTicked } from './logsEventTypes';
import {
  AUDIT_ACTION_LABEL,
  SEVERITY_LABEL,
  SEVERITY_LEVEL,
  actionLabel,
  eventTitle,
  formatWhen,
  kindKey,
} from './logLabels';
import { PAGE_SIZE, useScannedList } from './logsData';
import { endedWords } from './search/searchWords';
import logStyles from './logs.module.css';
import styles from './screens.module.css';

type Tab = 'events' | 'audit';
type Range = 'any' | 'today' | 'day' | 'week' | 'custom';

interface Filters {
  search: string;
  severities: readonly EventSeverity[];
  /** The groups chosen in the Source filter (Camera, Camera status, Server); none is every one. */
  groups: readonly string[];
  /** `source|kind` keys: a kind is always chosen under its own source. */
  kinds: readonly string[];
  actions: readonly string[];
  outcomes: readonly string[];
  /** The audit tab's one user or access token, by id (the server's `actor`); empty is anyone, the server included. */
  actor: string;
  cameras: readonly string[];
  /** Every camera was cleared: nothing is listed until one is ticked again (ticked = shown). */
  noCameras: boolean;
  /** Every event type was cleared: nothing is listed until one is ticked again (ticked = shown). */
  noTypes: boolean;
  range: Range;
  /** `datetime-local` values of a custom range. */
  from: string;
  to: string;
}

const NO_FILTERS: Filters = {
  search: '',
  severities: [],
  groups: [],
  kinds: [],
  actions: [],
  outcomes: [],
  actor: '',
  cameras: [],
  noCameras: false,
  noTypes: false,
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

/** The wire sources a group's events have: the server asks by one source, the rest is kept here. */
function wireSourcesOf(group: string): string[] {
  if (group === SERVER_GROUP) return ['system'];
  if (group === CAMERA_STATUS_GROUP) return ['onvif_profile_t'];
  if (group === CAMERA_GROUP) return ['onvif_profile_t', 'onvif_profile_m'];
  return [group.replace(/^source:/, '')];
}

function eventQuery(filters: Filters, now: number): EventQuery {
  // Whole groups and single kinds are a union: the server is asked by a source only when all of
  // them are in one, and by a kind only when that kind is all there is.
  const sources = new Set([
    ...filters.groups.flatMap(wireSourcesOf),
    ...filters.kinds.map((key) => key.split('|')[0] ?? ''),
  ]);
  const kind = filters.groups.length === 0 ? only(filters.kinds)?.split('|')[1] : undefined;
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
    ...(filters.actor === '' ? {} : { actor: filters.actor }),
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
  groupOfEvent: (event: BoxEventModel) => string,
): boolean {
  const group = groupOfEvent(event);
  return (
    (filters.severities.length === 0 || filters.severities.includes(event.severity)) &&
    // The Event type tree: a whole group or a kind of its own, either one; nothing chosen is all.
    !filters.noTypes &&
    (filters.groups.length + filters.kinds.length === 0 ||
      filters.groups.includes(group) ||
      filters.kinds.includes(kindKey(event.source, event.kind))) &&
    !filters.noCameras &&
    (filters.cameras.length === 0 ||
      (event.cameraId !== null && filters.cameras.includes(event.cameraId))) &&
    includes(
      `${eventTitle(event)} ${event.message} ${cameraName(event.cameraId)} ${groupWords(group)}`,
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
    !filters.noCameras &&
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
    <span className={logStyles.logGlyph}>
      <Icon icon={icon} />
      <span className="sr-only">{word}</span>
    </span>
  );
}

const eventGlyph = (event: BoxEventModel) =>
  event.cameraId === null ? (
    <Glyph icon={Server} word="Server" />
  ) : (
    <Glyph icon={Camera} word="Camera" />
  );

function TokenGlyph() {
  const { t } = useTranslation('core');
  return <Glyph icon={KeyRound} word={t('accessTokens.one')} />;
}

function ModuleGlyph() {
  const { t } = useTranslation('core');
  return <Glyph icon={Puzzle} word={t('logs.module')} />;
}

function auditGlyph(entry: AuditEntryModel) {
  if (entry.actorKind === 'user') return <Glyph icon={User} word="User" />;
  if (entry.actorKind === 'share') return <Glyph icon={Link2} word="Share link" />;
  if (entry.actorKind === 'token') return <TokenGlyph />;
  if (entry.actorKind === 'module') return <ModuleGlyph />;
  return <Glyph icon={Server} word="Server" />;
}

function actorName(t: TFunction, entry: AuditEntryModel): string {
  if (entry.actorName) return entry.actorName;
  if (entry.actorKind === 'token') return t('accessTokens.one');
  if (entry.actorKind === 'module') return t('logs.module');
  return entry.actorKind === 'share' ? 'Share link' : 'Server';
}

/** The source of an event, in its own cell; a drawn source has its fill (outlined, filled or tinted) beside it. */
function SourceCell({
  event,
  group,
  column = false,
}: {
  event: BoxEventModel;
  group: string;
  /** In the table's column, where a row without a swatch keeps its room so the words line up. */
  column?: boolean;
}) {
  const { source } = event;
  // The camera's alarms and Bullseye's detections carry how their marks are drawn (outlined
  // alarms, filled analytics, tinted Bullseye detections); status reports and Bullseye's plain
  // motion draw no mark.
  const drawn = group !== CAMERA_STATUS_GROUP && isDrawnSource(source);
  return (
    <span
      className={cx(logStyles.logName, logStyles.logSourceName)}
      title={drawn ? sourceDrawn(source) : undefined}
    >
      {drawn ? (
        <SourceGlyph source={source} />
      ) : (
        column && <span className={logStyles.logSwatchRoom} aria-hidden="true" />
      )}
      <span>{groupWords(group)}</span>
    </span>
  );
}

/** The kind of an event, in its own cell, with its glyph for a camera alarm. */
function KindCell({ event, status }: { event: BoxEventModel; status: boolean }) {
  return (
    <span className={logStyles.logName}>
      {isDrawnSource(event.source) && !status ? (
        <EventGlyph look={kindLook(event.source, event.kind)} />
      ) : (
        <span className={logStyles.logGlyphRoom} aria-hidden="true" />
      )}
      <span className={logStyles.logKindText}>{eventTitle(event)}</span>
      {event.end === null && <Badge variant="subtle">Ongoing</Badge>}
      {endedWords(event) !== null && <Badge variant="subtle">{endedWords(event)}</Badge>}
    </span>
  );
}

function SeverityCell({ severity }: { severity: EventSeverity }) {
  return (
    <span className={logStyles.logSeverity}>
      <Severity level={SEVERITY_LEVEL[severity]} label={SEVERITY_LABEL[severity]} />
      <span>{SEVERITY_LABEL[severity]}</span>
    </span>
  );
}

/** How many rows the log's skeleton draws: about a screen's worth. */
const SKELETON_ROWS = 8;

/** The log while its first page is on its way: rows in the table's shape, or the phone's cards. */
function LogSkeleton({ label, phone }: { label: string; phone: boolean }) {
  const rows = Array.from({ length: SKELETON_ROWS }, (_, row) => row);
  return (
    <SkeletonGroup label={label}>
      {rows.map((row) =>
        phone ? (
          <div key={row} className={logStyles.logSkeletonRow} data-phone="">
            <Skeleton width="45%" />
            <Skeleton width={row % 2 === 0 ? '85%' : '65%'} />
            <Skeleton width="35%" />
          </div>
        ) : (
          <div key={row} className={logStyles.logSkeletonRow}>
            <Skeleton shape="round" width={16} height={16} />
            <Skeleton width={140} />
            <Skeleton width={110} />
            <span className={logStyles.logSkeletonText}>
              <Skeleton width={row % 2 === 0 ? '80%' : '60%'} />
            </span>
            <Skeleton width={90} />
            <Skeleton width={130} />
          </div>
        ),
      )}
    </SkeletonGroup>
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
  const { t } = useTranslation('core');
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  // The filter column sits beside the table from 1024 px, as Search's does; narrower, the table
  // keeps the width and the filters open in a sheet.
  const desktop = useMediaQuery(DESKTOP_QUERY);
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
  // The kinds and their classes, shared with Search and the timeline; an unclassed kind asks again.
  const { kinds, classes, note } = useEventKinds();
  const isStatus = useCallback(
    (event: Pick<BoxEventModel, 'source' | 'kind'>) =>
      isCameraStatus(classes, event.source, event.kind),
    [classes],
  );
  const groupOfEvent = useCallback(
    (event: Pick<BoxEventModel, 'source' | 'kind'>) =>
      groupOfKind(classes, event.source, event.kind),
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
    return () => {
      current = false;
    };
  }, [api]);

  // The audit tab's Who filter picks from the box's users; the id goes to the server, so a name's
  // case never matters. A deleted user is not listed.
  const [users, setUsers] = useState<UserSummary[]>([]);
  // A link from Settings › API opens the lines of one access token: the tokens give its name.
  const [tokens, setTokens] = useState<AccessToken[]>([]);
  const auditTab = tab === 'audit';
  useEffect(() => {
    if (!auditTab) return;
    let current = true;
    api.listUsers().then(
      (list) => {
        if (current) setUsers(list);
      },
      () => undefined,
    );
    api.listAccessTokens().then(
      (list) => {
        if (current) setTokens(list);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, auditTab]);

  const cameraNames = useMemo(
    () => new Map(devices.map((device) => [device.id, device.name])),
    [devices],
  );
  const cameraName = (id: string | null) => (id === null ? '' : (cameraNames.get(id) ?? id));

  // A load asks the server with what it can filter by and keeps what it cannot; both are in the key.
  const filterKey = JSON.stringify(filters);
  // Read through the shared live hook: it hears the events socket while the tab is open.
  const reader = useLiveEventQuery({
    enabled: tab === 'events',
    onEvent: (event) => {
      heardEvent(event);
    },
    onResync: () => {
      events.refresh();
    },
  });
  const events = useScannedList<BoxEventModel>(
    tab === 'events',
    `events:${filterKey}`,
    // Every camera or every type cleared: nothing to ask for, so the server is not asked.
    (before) =>
      filters.noCameras || filters.noTypes
        ? Promise.resolve({ items: [] })
        : reader.eventsPage({ ...eventQuery(filters, Date.now()), ...(before ? { before } : {}) }),
    (event) => eventKept(event, filters, cameraName, groupOfEvent),
  );
  const audit = useScannedList<AuditEntryModel>(
    tab === 'audit',
    `audit:${filterKey}`,
    (before) =>
      filters.noCameras
        ? Promise.resolve({ items: [] })
        : api
            .listAudit({ ...auditQuery(filters, Date.now()), ...(before ? { before } : {}) })
            .then((items) => ({ items })),
    (entry) => auditKept(entry, filters, cameraName),
  );
  // Whose lines are listed: a user or, by a link from Settings › API, an access token. One that is gone is in no list any more,
  // and the lines of what it did itself still give its name; those of what was done to it are an administrator's.
  const namedInLines =
    filters.actor === '' || audit.state.status !== 'ready'
      ? undefined
      : audit.state.rows.find((entry) => entry.actorKind === 'token' && entry.actorName)?.actorName;
  const actorOptions = useMemo(() => {
    const named = users.map((each) => ({ value: each.id, label: each.name }));
    const token = tokens.find((each) => each.id === filters.actor);
    const linked =
      filters.actor === '' || users.some((each) => each.id === filters.actor)
        ? []
        : [
            {
              value: filters.actor,
              label: token?.name ?? namedInLines ?? t('accessTokens.oneActor'),
            },
          ];
    return [{ value: '', label: 'Anyone' }, ...named, ...linked];
  }, [users, tokens, filters.actor, namedInLines, t]);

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
  // An event the server sent while the tab is open, new or a change of one listed.
  const heardEvent = (event: BoxEventModel) => {
    if (!eventKept(event, filters, cameraName, groupOfEvent) || !eventInRange(event, filters))
      return;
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
  };

  const list = tab === 'events' ? events : audit;
  const rows =
    list.state.status === 'ready' ? (list.state.rows as (BoxEventModel | AuditEntryModel)[]) : [];

  // ----- The filter column -----

  const loadedEvents = useMemo(
    () => (events.state.status === 'ready' ? events.state.rows : []),
    [events.state],
  );
  // A kind the server has not classed yet (a new vendor topic) asks for the kinds again, once.
  useEffect(() => {
    for (const event of loadedEvents) note(event.source, event.kind);
  }, [loadedEvents, note]);
  const loadedAudit = audit.state.status === 'ready' ? audit.state.rows : [];

  const cameraCounts = new Map<string, number>();
  for (const row of tab === 'events' ? loadedEvents : loadedAudit) {
    if (row.cameraId !== null)
      cameraCounts.set(row.cameraId, (cameraCounts.get(row.cameraId) ?? 0) + 1);
  }
  const cameraIds = [
    ...new Set([...devices.map((device) => device.id), ...cameraCounts.keys(), ...filters.cameras]),
  ];
  const cameraRows: CameraFilterCamera[] = cameraIds
    .map((id) => ({ id, name: cameraName(id), count: cameraCounts.get(id) ?? 0 }))
    .sort((a, b) => a.name.localeCompare(b.name));

  const severityCounts = new Map<string, number>();
  const kindCounts = new Map<string, number>();
  for (const event of loadedEvents) {
    severityCounts.set(event.severity, (severityCounts.get(event.severity) ?? 0) + 1);
    const key = kindKey(event.source, event.kind);
    kindCounts.set(key, (kindCounts.get(key) ?? 0) + 1);
  }
  // The Source filter is by group (Camera, Camera status, Server), the same words as Search's.
  const groupCounts = new Map<string, number>();
  for (const event of loadedEvents) {
    const group = groupOfEvent(event);
    groupCounts.set(group, (groupCounts.get(group) ?? 0) + 1);
  }
  const kindsByGroup = new Map<string, { source: string; kind: string }[]>();
  const keyed = new Map<string, { source: string; kind: string }>();
  for (const { source, kind } of kinds) keyed.set(kindKey(source, kind), { source, kind });
  for (const key of filters.kinds) {
    const bar = key.indexOf('|');
    if (!keyed.has(key)) keyed.set(key, { source: key.slice(0, bar), kind: key.slice(bar + 1) });
  }
  for (const pair of keyed.values()) {
    const group = groupOfEvent(pair);
    kindsByGroup.set(group, [...(kindsByGroup.get(group) ?? []), pair]);
  }
  for (const list of kindsByGroup.values()) list.sort(compareKinds);
  const groups = [...new Set([...kindsByGroup.keys(), ...filters.groups])].sort(compareGroups);
  const typeGroups = groups.map((group) => ({ group, pairs: kindsByGroup.get(group) ?? [] }));
  const typeChecked = logsTicked(typeGroups, { ...filters, none: filters.noTypes });
  const typeItems: CheckboxTreeItem[] = typeGroups.map(({ group, pairs }) => {
    const labels = kindLabelsInGroup(pairs);
    const words = groupWords(group);
    return {
      id: groupItemId(group),
      label: <Truncate>{words}</Truncate>,
      count: groupCounts.get(group) ?? 0,
      title: words,
      fold: groupStartsOpen(group) || typeChecked.has(groupItemId(group)) ? 'open' : 'folded',
      children: pairs.map(({ source, kind }) => {
        const leaf = labels.get(`${source}.${kind}`) ?? kind;
        return {
          id: kindItemId(group, source, kind),
          label: <Truncate>{leaf}</Truncate>,
          count: kindCounts.get(kindKey(source, kind)) ?? 0,
          title: leaf,
        };
      }),
    };
  });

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
        (filters.groups.length > 0 ? 1 : 0) +
        (filters.kinds.length > 0 ? 1 : 0) +
        (filters.noTypes ? 1 : 0)
      : (filters.actions.length > 0 ? 1 : 0) +
        (filters.outcomes.length > 0 ? 1 : 0) +
        (filters.actor === '' ? 0 : 1)) +
    (filters.cameras.length > 0 || filters.noCameras ? 1 : 0) +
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
      top={inSheet || !desktop ? undefined : searchField}
      footer={
        activeCount > 0 ? (
          <Button variant="link" onClick={clearFilters}>
            Clear filters
          </Button>
        ) : undefined
      }
    >
      {/* Search's order: Cameras (with their search), Event type, then what only the log has. */}
      <CameraFilterGroup
        cameras={cameraRows}
        chosen={filters.cameras}
        none={filters.noCameras}
        onChange={({ chosen, none }) => {
          setFilters((last) => ({ ...last, cameras: chosen, noCameras: none }));
        }}
      />
      {tab === 'events' && (
        <>
          {/* The Event type tree of Search: the groups, each with its kinds (a kind stays a kind
              of its own wire source); Camera status is folded until it holds a choice. */}
          <Collapsible title="Event type" defaultOpen className={logStyles.logTypes}>
            <Group>
              <CheckboxTree
                label="Event type"
                items={typeItems}
                checked={typeChecked}
                tickParents
                mixedTicksAll
                onChange={(next) => {
                  setFilters((last) => {
                    const { none, ...types } = logsSelectionChange(
                      typeGroups,
                      { ...last, none: last.noTypes },
                      next,
                    );
                    return { ...last, ...types, noTypes: none };
                  });
                }}
              />
            </Group>
          </Collapsible>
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
            // It acts on the actions, so it is in their group.
            after={
              <div>
                <Button
                  variant="link"
                  className={logStyles.logTouch}
                  onClick={() => {
                    setFilters((last) => ({
                      ...last,
                      actions: everyActionChosen ? [] : [...AUDIT_ACTIONS],
                    }));
                  }}
                >
                  {everyActionChosen ? 'Clear actions' : 'Select all actions'}
                </Button>
              </div>
            }
          />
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
          {/* One at a time, a user or an access token: the server takes one actor. */}
          <Collapsible title="Who" defaultOpen className={logStyles.logTypes}>
            <Group>
              <Select
                label="Who"
                hideLabel
                options={actorOptions}
                value={filters.actor}
                onChange={(event) => {
                  setFilters((last) => ({ ...last, actor: event.target.value }));
                }}
              />
            </Group>
          </Collapsible>
        </>
      )}
      <div className={logStyles.logTime}>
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
        render: (event) => <SourceCell event={event} group={groupOfEvent(event)} column />,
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
        minWidth: 240,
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
          <time
            dateTime={event.start}
            className={event.id === fresh ? logStyles.logFresh : undefined}
          >
            {formatWhen(event.start, now)}
          </time>
        ),
      },
    ],
    [fresh, now, isStatus, groupOfEvent],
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
          <span className={logStyles.logName}>
            <span>{actionLabel(entry.action)}</span>
            {entry.outcome === 'refused' && <Badge variant="subtle">Refused</Badge>}
          </span>
        ),
      },
      {
        key: 'who',
        header: 'Who',
        width: 140,
        render: (entry) => <span>{actorName(t, entry)}</span>,
      },
      {
        key: 'description',
        header: 'Description',
        minWidth: 240,
        render: (entry) => (
          <span>
            {entry.description}
            {entry.count > 1 && <span className={logStyles.logSource}> ({entry.count} times)</span>}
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
    [now, t],
  );

  // An empty list is an EmptyState (patterns/feedback.md, Empty): one line, and Clear filters
  // where the filters emptied it.
  const emptyText = filters.noCameras
    ? 'No camera chosen'
    : tab === 'events' && filters.noTypes
      ? 'No event type chosen'
      : activeCount > 0
        ? tab === 'events'
          ? 'No events match the filters'
          : 'No audit entries match the filters'
        : tab === 'events'
          ? 'No events yet'
          : 'No audit entries yet';
  const empty = (
    <EmptyState
      icon={activeCount > 0 ? ListFilter : undefined}
      action={activeCount > 0 ? { label: 'Clear filters', onClick: clearFilters } : undefined}
    >
      {emptyText}
    </EmptyState>
  );

  const label = tab === 'events' ? 'Events' : 'Audit log';

  const phoneList = (
    <ul aria-label={label} className={logStyles.logCards}>
      {tab === 'events'
        ? (rows as BoxEventModel[]).map((event) => (
            <li key={event.id} className={logStyles.logCard}>
              <span className={logStyles.logCardHead}>
                {eventGlyph(event)}
                <KindCell event={event} status={isStatus(event)} />
                <span className={logStyles.logSource}>
                  <SourceCell event={event} group={groupOfEvent(event)} />
                </span>
              </span>
              <span className={logStyles.logCardText}>{event.message}</span>
              <span className={logStyles.logCardMeta}>
                <SeverityCell severity={event.severity} />
                <time
                  dateTime={event.start}
                  className={event.id === fresh ? logStyles.logFresh : undefined}
                >
                  {formatWhen(event.start, now)}
                </time>
              </span>
            </li>
          ))
        : (rows as AuditEntryModel[]).map((entry) => (
            <li key={entry.id} className={logStyles.logCard}>
              <span className={logStyles.logCardHead}>
                {auditGlyph(entry)}
                <span className={logStyles.logName}>
                  <span>{actionLabel(entry.action)}</span>
                  {entry.outcome === 'refused' && <Badge variant="subtle">Refused</Badge>}
                </span>
              </span>
              <span className={logStyles.logCardText}>
                {entry.description}
                {entry.count > 1 && ` (${entry.count} times)`}
              </span>
              <span className={logStyles.logCardMeta}>
                <span>{actorName(t, entry)}</span>
                <time dateTime={entry.at}>{formatWhen(entry.at, now)}</time>
              </span>
            </li>
          ))}
    </ul>
  );

  const status = list.state.status;
  const body = (
    <>
      {status === 'loading' && <LogSkeleton label={label} phone={phone} />}
      {list.state.status === 'failed' && (
        <LoadFailure error={list.state.error} onRetry={list.retry}>
          <div role="alert" className={`${styles.message} ${styles.messageError}`}>
            <span>
              The {label.toLowerCase()} could not be loaded. {describeError(list.state.error).title}
              .
            </span>
            <Button onClick={list.retry}>Try again</Button>
          </div>
        </LoadFailure>
      )}
      {status === 'ready' && rows.length === 0 && (phone ? empty : null)}
      {status === 'ready' &&
        (phone ? (
          rows.length > 0 && phoneList
        ) : tab === 'events' ? (
          <div className={logStyles.logTableScroll}>
            <Table
              label={label}
              columns={eventColumns}
              rows={rows as BoxEventModel[]}
              rowKey={(event) => event.id}
              empty={empty}
              className={logStyles.logTable}
            />
          </div>
        ) : (
          <div className={logStyles.logTableScroll}>
            <Table
              label={label}
              columns={auditColumns}
              rows={rows as AuditEntryModel[]}
              rowKey={(entry) => entry.id}
              empty={empty}
              className={logStyles.logTable}
            />
          </div>
        ))}
      {list.state.status === 'ready' && list.state.cursor !== null && (
        <div className={logStyles.logMore}>
          {list.moreError !== null && (
            <LoadFailure quiet error={list.moreError} onRetry={list.more}>
              <div role="alert" className={`${styles.message} ${styles.messageError}`}>
                <span>More could not be loaded. {describeError(list.moreError).title}.</span>
              </div>
            </LoadFailure>
          )}
          {/* eslint-disable-next-line bullseye/saving-fields -- It reads more; the filters stay. */}
          <Button className={logStyles.logTouch} onClick={list.more} waiting={list.loadingMore}>
            {list.moreError !== null ? 'Try again' : 'Load more'}
          </Button>
        </div>
      )}
    </>
  );

  return (
    <section aria-label="Logs" className={logStyles.logScreen}>
      {desktop && filterColumn(false)}
      <div className={logStyles.logContent}>
        <div className={logStyles.logToolbar}>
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
            className={logStyles.logTabs}
          />
          {!desktop && (
            <div className={logStyles.logPhoneTools}>
              {searchField}
              <Button
                onClick={() => {
                  setSheet(true);
                }}
              >
                <Icon icon={ListFilter} />
                Filters
                {activeCount > 0 && <span className={logStyles.logFilterCount}>{activeCount}</span>}
              </Button>
            </div>
          )}
        </div>
        <Status className="sr-only">{announcement}</Status>
        <TabPanel idBase={idBase} value={tab}>
          {body}
        </TabPanel>
      </div>
      {sheet && !desktop && (
        <Modal
          title="Filters"
          onClose={() => {
            setSheet(false);
          }}
        >
          <div className={logStyles.logSheet}>{filterColumn(true)}</div>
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
