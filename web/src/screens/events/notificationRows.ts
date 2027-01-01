import {
  FILTER_SYSTEM_PREFIX,
  SYSTEM_TRIGGERS,
  type Device,
  type FilterCondition,
  type FilterListGroup,
  type FilterSubscription,
  type FilterSubscriptionDraft,
  type NoticeLevel,
  type SavedFilter,
  type SubscriptionActivity,
  type SubscriptionChannel,
} from '../../api/types';
import { cameraPartWords, CAMERA_SOURCES, kindLabel, plainWords } from '../../events/eventWords';
import { CORE_GROUPS, filterSections, groupOf } from '../../filters/filterGroups';
import { notifyDraftOf } from '../../filters/notifyDraft';
import type { Going } from '../../filters/useNoDevice';
import { english } from '../../i18n/generated/english';
import { formatClock } from '../../time/boxTime';

/*
 * The Notifications tab's rows in words (the approved design): which group a
 * filter is listed under, its name in plain words (never a raw id), the urgency and an override's
 * channels, and when it last fired. Pure: the screen draws what these say.
 */

/** The box's own notices: "The box" at the top, each with its icon tile. */
export type BoxTrigger = (typeof SYSTEM_TRIGGERS)[number];

/** "The box": the box's own notices, above the filter groups. */
export const BOX_GROUP = 'box';
export const BOX_LABEL = 'Bullseye';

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

type HealthNoticeKey = keyof typeof english.core.healthNotices;

/**
 * A health notice's name, kept in the catalog (`core:healthNotices.*`). Read outside React, so it
 * takes the English message; the key is written whole so the catalog's checks see it used.
 */
function healthNotice(key: `healthNotices.${HealthNoticeKey}`): string {
  return english.core.healthNotices[key.slice('healthNotices.'.length) as HealthNoticeKey];
}

const BOX_NAMES: Readonly<Record<BoxTrigger, string>> = {
  camera_offline: 'Camera offline',
  camera_online: 'Camera back online',
  recorder_unreachable: 'Recorder not answering',
  bullseye_offline: 'Bullseye offline',
  storage_problem: 'Storage problem',
  camera_stream_down: healthNotice('healthNotices.streamDown'),
  camera_stream_down_ended: healthNotice('healthNotices.streamBack'),
  camera_stream_flapping: healthNotice('healthNotices.streamFlapping'),
  camera_stream_flapping_ended: healthNotice('healthNotices.streamSteady'),
  recording_degraded: healthNotice('healthNotices.recordingDegraded'),
  recording_degraded_ended: healthNotice('healthNotices.recordingFull'),
  recording_gaps: healthNotice('healthNotices.recordingGaps'),
  recording_gaps_ended: healthNotice('healthNotices.recordingWhole'),
  cameras_down_together: healthNotice('healthNotices.camerasDown'),
  cameras_down_together_ended: healthNotice('healthNotices.camerasBack'),
  mode_changed: 'Mode changed',
  update_ended: 'Automatic update ended',
  access_token_expiring: kindLabel('access_token_expiring'),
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

/** A logged notice's filter by its plain name; one deleted since is "A filter no longer listed". */
export function loggedFilterName(
  filter: Pick<SavedFilter, 'builtIn' | 'name'> | undefined,
): string {
  return filter ? plainFilterName(filter) : 'A filter no longer listed';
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

/** The panel's line under the name: "3 today, last at 14:02", "None today, last 12 d ago" or "Nothing sent yet". */
export function activityText(activity: SubscriptionActivity | undefined, now: number): string {
  if (activity === undefined) return 'Nothing sent yet';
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
  /** `box` for the box's own notices; else the filter's group (`filters/filterGroups`). */
  group: string;
  box: BoxTrigger | null;
  subscription: FilterSubscription | null;
  activity: SubscriptionActivity | undefined;
}

/** How the row tells me, or would once it is turned on: as its filter's urgency says. */
export const goingOf = ({ filter, subscription }: NoticeRow): Going => ({
  draft: notifyDraftOf(subscription),
  urgency: subscription?.urgency ?? filter.urgency ?? 'normal',
});

/** A group of rows under its heading. */
export interface RowGroup {
  key: string;
  label: string;
  rows: NoticeRow[];
}

/**
 * A system filter of one event kind (`system:onvif_profile_m.person`, a camera's row a box keeps
 * until Camera alarms): not in the approved design, so listed only while I am subscribed to it,
 * and then by its plain name.
 */
export function isEventRow(filter: Pick<SavedFilter, 'builtIn'>): boolean {
  return systemTriggerOf(filter) !== null && boxTriggerOf(filter) === null;
}

/**
 * The filters I may be notified by: the box's notices, All events and Detections, mine and the
 * public ones; a kind's own system filter only while I am subscribed to it.
 */
export function noticeRows(
  filters: readonly SavedFilter[],
  meId: string | undefined,
  subscriptions: ReadonlyMap<string, FilterSubscription>,
  activity: ReadonlyMap<string, SubscriptionActivity>,
): NoticeRow[] {
  return filters
    .filter((filter) => filter.ownerUserId === null || filter.ownerUserId === meId)
    .filter((filter) => !isEventRow(filter) || subscriptions.has(filter.id))
    .map((filter) => {
      const box = boxTriggerOf(filter);
      return {
        filter,
        name: plainFilterName(filter),
        group: box !== null ? BOX_GROUP : groupOf(filter, meId ?? null),
        box,
        subscription: subscriptions.get(filter.id) ?? null,
        activity: activity.get(filter.id),
      };
    });
}

/** The box's notices in their own order. */
const boxSorted = (rows: readonly NoticeRow[]) =>
  [...rows].sort(
    (a, b) =>
      SYSTEM_TRIGGERS.indexOf(a.box ?? 'camera_offline') -
      SYSTEM_TRIGGERS.indexOf(b.box ?? 'camera_offline'),
  );

/**
 * The filters' rows in the filter lists' one grouping (`filterSections`: the box's groups in its
 * order, System's built-ins first, never an empty group), each under its group's label.
 */
function sectioned(rows: readonly NoticeRow[], groups: readonly FilterListGroup[]): RowGroup[] {
  const byId = new Map(rows.map((row) => [row.filter.id, row]));
  return filterSections(
    rows.map((row) => row.filter),
    groups,
  ).map((section) => ({
    key: section.id,
    label: section.label ?? groups.find((group) => group.id === section.id)?.label ?? 'System',
    rows: section.filters.flatMap((filter) => byId.get(filter.id) ?? []),
  }));
}

/** The Filters view: "The box" first, then the filter groups as every filter list draws them. */
export function groupsByKind(
  rows: readonly NoticeRow[],
  groups: readonly FilterListGroup[] = CORE_GROUPS,
): RowGroup[] {
  const box = boxSorted(rows.filter((row) => row.box !== null));
  return [
    ...(box.length > 0 ? [{ key: BOX_GROUP, label: BOX_LABEL, rows: box }] : []),
    ...sectioned(
      rows.filter((row) => row.box === null),
      groups,
    ),
  ];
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
  'cameras_down_together',
  'cameras_down_together_ended',
  'mode_changed',
  'update_ended',
  'access_token_expiring',
];

/**
 * The Cameras view: the box-wide notices first ("The box"), then under each camera's name
 * everything that can notify from it (a filter with no camera condition under every one).
 */
export function groupsByCamera(
  rows: readonly NoticeRow[],
  devices: readonly Device[],
  groups: readonly FilterListGroup[] = CORE_GROUPS,
): RowGroup[] {
  const boxWide = rows.filter((row) => row.box !== null && BOX_WIDE.includes(row.box));
  const perCamera = rows.filter((row) => !boxWide.includes(row));
  const result: RowGroup[] = [];
  if (boxWide.length > 0)
    result.push({ key: BOX_GROUP, label: BOX_LABEL, rows: boxSorted(boxWide) });
  for (const device of devices) {
    const from = perCamera.filter((row) => firesFrom(row.filter, device.id));
    if (from.length > 0)
      result.push({
        key: `camera:${device.id}`,
        label: device.name,
        // In the same order as the Filters view: the box's notices, then each filter group's.
        rows: groupsByKind(from, groups).flatMap((group) => group.rows),
      });
  }
  return result;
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

/** The whole of a subscription as a draft: a PUT replaces it, so what is left out would be lost. */
export function draftOf(
  subscription: FilterSubscription,
  change: Partial<FilterSubscriptionDraft>,
): FilterSubscriptionDraft {
  return {
    channels: subscription.followsLevel ? null : subscription.channels,
    level: subscription.level,
    breakSeconds: subscription.breakSeconds,
    pausedUntil: subscription.pausedUntil,
    ...change,
  };
}

/** What one control changes of a subscription, told from the newest one as its save is sent. */
export type SubscriptionChange = (now: FilterSubscription) => Partial<FilterSubscriptionDraft>;
