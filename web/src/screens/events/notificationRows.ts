import {
  FILTER_SYSTEM_PREFIX,
  SYSTEM_TRIGGERS,
  type Device,
  type FilterCondition,
  type FilterSubscription,
  type NoticeLevel,
  type SavedFilter,
  type SubscriptionActivity,
  type SubscriptionChannel,
} from '../../api/types';
import { cameraPartWords, CAMERA_SOURCES, kindLabel, plainWords } from '../../events/eventWords';
import { formatClock } from '../../time/boxTime';

/*
 * The Notifications tab's rows in words (the approved design): which group a
 * filter is listed under, its name in plain words (never a raw id), the urgency and an override's
 * channels, and when it last fired. Pure: the screen draws what these say.
 */

/** The box's own notices: "The box" at the top, each with its icon tile. */
export type BoxTrigger = (typeof SYSTEM_TRIGGERS)[number];

/** The filter groups (fix/filter-groups-and-feed's System, Mine, Shared, Other people's), and the box's notices above them. */
export type NoticeGroup = 'box' | 'system' | 'mine' | 'shared' | 'other';

export const GROUP_ORDER: readonly NoticeGroup[] = ['box', 'system', 'mine', 'shared', 'other'];

export const GROUP_LABELS: Readonly<Record<NoticeGroup, string>> = {
  box: 'The box',
  system: 'System',
  mine: 'Mine',
  shared: 'Shared',
  other: "Other people's",
};

/**
 * The group a filter is listed under for me: the built-ins under System, a public filter under
 * Shared, my own private one under Mine and anyone else's under Other people's. The server's own
 * `group` (fix/filter-groups-and-feed, not on main yet) replaces this when it lands: the one place
 * to switch.
 */
export function filterGroupOf(
  filter: Pick<SavedFilter, 'builtIn' | 'visibility' | 'ownerUserId'> & { group?: string },
  meId: string | undefined,
): Exclude<NoticeGroup, 'box'> {
  const sent = filter.group;
  if (sent === 'system' || sent === 'mine' || sent === 'shared' || sent === 'other') return sent;
  if (filter.builtIn !== null) return 'system';
  if (filter.visibility === 'public') return 'shared';
  return filter.ownerUserId === meId ? 'mine' : 'other';
}

/** The trigger of a system filter's `builtIn`; null for any other filter. */
export function systemTriggerOf(filter: Pick<SavedFilter, 'builtIn'>): string | null {
  return filter.builtIn?.startsWith(FILTER_SYSTEM_PREFIX) === true
    ? filter.builtIn.slice(FILTER_SYSTEM_PREFIX.length)
    : null;
}

/** One of the box's own notices (camera offline and the rest); null for a filter. */
export function boxTriggerOf(filter: Pick<SavedFilter, 'builtIn'>): BoxTrigger | null {
  const trigger = systemTriggerOf(filter);
  return (SYSTEM_TRIGGERS as readonly string[]).includes(trigger ?? '')
    ? (trigger as BoxTrigger)
    : null;
}

const BOX_NAMES: Readonly<Record<BoxTrigger, string>> = {
  camera_offline: 'Camera offline',
  camera_online: 'Camera back online',
  recorder_unreachable: 'Recorder not answering',
  bullseye_offline: 'Bullseye offline',
  storage_problem: 'Storage problem',
};

/** Where a camera event comes from, kept in its name: a person from the camera and one from Bullseye never read alike. */
function sourceName(source: string): string {
  if (CAMERA_SOURCES.includes(source)) return `camera ${cameraPartWords(source).toLowerCase()}`;
  if (source === 'server_analytics') return 'Bullseye detections';
  return plainWords(source).toLowerCase();
}

/**
 * A filter's name in plain words: the box's notices by their own words, a camera event's own row
 * (`system:onvif_profile_t.motion`, named by its trigger on the box) as its kind and where it
 * comes from ("Motion (camera alarms)"), any other filter by its name.
 */
export function plainFilterName(filter: Pick<SavedFilter, 'builtIn' | 'name'>): string {
  const box = boxTriggerOf(filter);
  if (box !== null) return BOX_NAMES[box];
  const trigger = systemTriggerOf(filter);
  if (trigger !== null) {
    const dot = trigger.indexOf('.');
    if (dot < 0) return kindLabel(trigger);
    return `${kindLabel(trigger.slice(dot + 1))} (${sourceName(trigger.slice(0, dot))})`;
  }
  return filter.name;
}

export const LEVEL_NAMES: Readonly<Record<NoticeLevel, string>> = {
  normal: 'Normal',
  important: 'Important',
  critical: 'Critical',
};

const CHANNEL_NAMES: Readonly<Record<SubscriptionChannel, string>> = {
  push: 'push',
  email: 'e-mail',
};

/** An override's channels: "e-mail only", "push only", "push and e-mail". */
export function channelsText(channels: readonly SubscriptionChannel[]): string {
  const named = channels.map((channel) => CHANNEL_NAMES[channel]);
  if (named.length === 1) return `${named[0] ?? ''} only`;
  return named.join(' and ');
}

/** True while a pause set on the subscription lasts. */
export function isPaused(subscription: Pick<FilterSubscription, 'pausedUntil'>, now: number) {
  return subscription.pausedUntil !== null && Date.parse(subscription.pausedUntil) > now;
}

/**
 * What a row says under its name: the urgency, then the channels only when the subscription has
 * its own (an override), then a pause; "Off" with none.
 */
export function valueText(subscription: FilterSubscription | null, now: number): string {
  if (subscription === null) return 'Off';
  const parts = [LEVEL_NAMES[subscription.level]];
  if (!subscription.followsLevel) parts.push(channelsText(subscription.channels));
  if (isPaused(subscription, now) && subscription.pausedUntil !== null)
    parts.push(`paused until ${formatClock(subscription.pausedUntil)}`);
  return parts.join(', ');
}

const DAY_MS = 24 * 60 * 60 * 1000;

const sameDay = (a: number, b: number) => new Date(a).toDateString() === new Date(b).toDateString();

/** When it last fired, at a row's right: "22:14" today, "12 d" before, nothing when never. */
export function lastFiredText(lastAt: string | null | undefined, now: number): string {
  if (lastAt === null || lastAt === undefined) return '';
  const at = Date.parse(lastAt);
  if (Number.isNaN(at)) return '';
  if (sameDay(at, now)) return formatClock(at);
  return `${String(Math.max(1, Math.round((now - at) / DAY_MS)))} d`;
}

/** The panel's line under the name: "3 today, last at 14:02", "None today, last 12 d ago" or "Not yet". */
export function activityText(activity: SubscriptionActivity | undefined, now: number): string {
  if (activity === undefined) return 'Not yet';
  const at = Date.parse(activity.lastAt);
  const today = activity.today === 0 ? 'None today' : `${String(activity.today)} today`;
  return sameDay(at, now)
    ? `${today}, last at ${formatClock(at)}`
    : `${today}, last ${lastFiredText(activity.lastAt, now)} ago`;
}

/** One row of the tab: a filter I may subscribe to, my subscription to it, and its notices. */
export interface NoticeRow {
  filter: SavedFilter;
  name: string;
  group: NoticeGroup;
  box: BoxTrigger | null;
  subscription: FilterSubscription | null;
  activity: SubscriptionActivity | undefined;
}

/** A group of rows under its heading. */
export interface RowGroup {
  key: string;
  label: string;
  rows: NoticeRow[];
}

/** The filters I may be notified by: the built-ins, the system ones, mine and the public ones. */
export function noticeRows(
  filters: readonly SavedFilter[],
  meId: string | undefined,
  subscriptions: ReadonlyMap<string, FilterSubscription>,
  activity: ReadonlyMap<string, SubscriptionActivity>,
): NoticeRow[] {
  return filters
    .filter((filter) => filter.ownerUserId === null || filter.ownerUserId === meId)
    .map((filter) => {
      const box = boxTriggerOf(filter);
      return {
        filter,
        name: plainFilterName(filter),
        group: box !== null ? 'box' : filterGroupOf(filter, meId),
        box,
        subscription: subscriptions.get(filter.id) ?? null,
        activity: activity.get(filter.id),
      };
    });
}

/** Within a group: the box's notices in their own order, the built-ins first, then as the server lists them. */
function rank(row: NoticeRow): number {
  if (row.box !== null) return SYSTEM_TRIGGERS.indexOf(row.box);
  if (row.filter.builtIn === 'all_events') return 0;
  if (row.filter.builtIn === 'detections') return 1;
  return 2;
}

const sorted = (rows: readonly NoticeRow[]) =>
  rows
    .map((row, at) => ({ row, at }))
    .sort((a, b) => rank(a.row) - rank(b.row) || a.at - b.at)
    .map(({ row }) => row);

/** The Filters view: the box's notices, then System, Mine, Shared, Other people's; empty groups left out. */
export function groupsByKind(rows: readonly NoticeRow[]): RowGroup[] {
  return GROUP_ORDER.map((group) => ({
    key: group,
    label: GROUP_LABELS[group],
    rows: sorted(rows.filter((row) => row.group === group)),
  })).filter((group) => group.rows.length > 0);
}

/** True when a filter's conditions let an event of this camera through (no camera condition: every camera). */
export function firesFrom(filter: Pick<SavedFilter, 'conditions'>, cameraId: string): boolean {
  const all: readonly FilterCondition[] = filter.conditions?.all ?? [];
  return all.every((condition) => {
    if (condition.kind !== 'camera') return true;
    const { include, leaveOut } = condition as { include: string[]; leaveOut: string[] };
    return (include.length === 0 || include.includes(cameraId)) && !leaveOut.includes(cameraId);
  });
}

/** The box-wide notices: about no camera, so never under one. */
const BOX_WIDE: readonly BoxTrigger[] = [
  'recorder_unreachable',
  'bullseye_offline',
  'storage_problem',
];

/**
 * The Cameras view: the box-wide notices first ("The box"), then under each camera's name
 * everything that can notify from it (a filter with no camera condition under every one).
 */
export function groupsByCamera(rows: readonly NoticeRow[], devices: readonly Device[]): RowGroup[] {
  const boxWide = rows.filter((row) => row.box !== null && BOX_WIDE.includes(row.box));
  const perCamera = rows.filter((row) => !boxWide.includes(row));
  const groups: RowGroup[] = [];
  if (boxWide.length > 0)
    groups.push({ key: 'box', label: GROUP_LABELS.box, rows: sorted(boxWide) });
  for (const device of devices) {
    const from = perCamera.filter((row) => firesFrom(row.filter, device.id));
    if (from.length > 0)
      groups.push({
        key: `camera:${device.id}`,
        label: device.name,
        rows: GROUP_ORDER.flatMap((group) => sorted(from.filter((row) => row.group === group))),
      });
  }
  return groups;
}

/** Rows whose name has these words (the search field), the groups that keep none left out. */
export function searched(groups: readonly RowGroup[], words: string): RowGroup[] {
  const wanted = words.trim().toLowerCase();
  if (wanted === '') return [...groups];
  return groups
    .map((group) => ({
      ...group,
      rows: group.rows.filter((row) => row.name.toLowerCase().includes(wanted)),
    }))
    .filter((group) => group.rows.length > 0);
}
