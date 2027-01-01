// What a subscription is while it is edited, and its words. Apart from the fields that draw it, so that
// what only reads or sends a subscription does not load the form with it.
import type { TFunction } from 'i18next';
import type {
  DeliverySettings,
  FilterSubscription,
  FilterSubscriptionDraft,
  NoticeLevel,
  SubscriptionChannel,
} from '../api/types';
import { nudged } from './urgencyWords';

/**
 * A subscription as the editor holds it until Save: my nudge of the filter's urgency,
 * the break, the pause, the channels.
 */
export interface NotifyDraft {
  nudge: number;
  /** The nudge keeps a level from before (it goes as that level went); false once I choose one. */
  kept: boolean;
  breakSeconds: number | null;
  /** `keep` (as it is), `none` (not paused) or hours from the save. */
  pause: string;
  /** False: the level's channels in Settings; true: `channels`, this filter's own. */
  custom: boolean;
  channels: string[];
}

/** What turning Notify me on starts with: the filter's urgency, by the level's channels in Settings. */
export const NEW_NOTIFY: NotifyDraft = {
  nudge: 0,
  kept: false,
  breakSeconds: null,
  pause: 'keep',
  custom: false,
  channels: ['push'],
};

export function notifyDraftOf(subscription: FilterSubscription | null): NotifyDraft {
  if (subscription === null) return NEW_NOTIFY;
  return {
    nudge: subscription.nudge,
    kept: subscription.nudgeKept === true,
    breakSeconds: subscription.breakSeconds,
    pause: 'keep',
    custom: !subscription.followsLevel,
    channels: subscription.followsLevel ? ['push'] : [...subscription.channels],
  };
}

export const sameNotify = (a: NotifyDraft, b: NotifyDraft) =>
  a.nudge === b.nudge &&
  a.breakSeconds === b.breakSeconds &&
  a.pause === b.pause &&
  a.custom === b.custom &&
  (!a.custom || a.channels.join(',') === b.channels.join(','));

/** What Save sends for a held subscription. */
export function subscriptionDraftOf(
  draft: NotifyDraft,
  pausedUntil: string | null,
  now = Date.now(),
): FilterSubscriptionDraft {
  return {
    channels: draft.custom ? (draft.channels as SubscriptionChannel[]) : null,
    nudge: draft.nudge,
    breakSeconds: draft.breakSeconds,
    pausedUntil:
      draft.pause === 'keep'
        ? pausedUntil
        : draft.pause === 'none'
          ? null
          : new Date(now + Number(draft.pause) * 3_600_000).toISOString(),
  };
}

/** "Paused until 7 Nov 2026, 18:00"; null while it is not paused at `now`. */
export function pausedUntilWords(
  t: TFunction,
  pausedUntil: string | null,
  now: number,
): string | null {
  if (pausedUntil === null || Date.parse(pausedUntil) <= now) return null;
  return t('filters.notify.pausedUntil', { until: untilWords(pausedUntil) });
}

/** "7 Nov 2026, 18:00". */
export const untilWords = (moment: string) =>
  new Date(moment).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' });

/** The channels its notices go by: its own or its level's in my Settings, of those Bullseye sends by. */
export const channelsOf = (
  draft: NotifyDraft,
  urgency: NoticeLevel,
  delivery: DeliverySettings,
): string[] =>
  (draft.custom ? draft.channels : delivery.channels[nudged(urgency, draft.nudge)]).filter((one) =>
    delivery.available.includes(one),
  );

/**
 * The channels its notices go by (`on`), and those of them that reach me now: push only with a device
 * of mine, known from my devices themselves (`noDevice`), any other unless the server says it cannot
 * (no mail server, no address). The one place that knows it, for the hint and for the sentence.
 */
export function reachOf(
  draft: NotifyDraft,
  urgency: NoticeLevel,
  delivery: DeliverySettings,
  noDevice: boolean,
): { on: string[]; reaching: string[] } {
  const on = channelsOf(draft, urgency, delivery);
  const reaching = on.filter((one) =>
    one === 'push' ? !noDevice : !delivery.unreachable?.some(({ channel }) => channel === one),
  );
  return { on, reaching };
}

/**
 * What comes to me of a filter's matches: `off` when Notify me is, nothing without a channel, with
 * none that reaches me (push without a device, else the first channel that is not set up), or in a pause.
 */
export type Telling =
  'on' | 'off' | 'noChannel' | 'noDevice' | { notSetUp: string } | { pausedUntil: string };

/**
 * What would come to me once `draft` is saved, by my channels and my pause in Settings too, as the
 * server decides it: a critical notice goes through the pause of all, never through the filter's own,
 * and like any other it needs a channel that reaches me.
 */
export function tellingOf(
  {
    draft,
    pausedUntil,
    urgency,
    delivery,
    noDevice,
  }: {
    draft: NotifyDraft;
    /** The filter's own pause as stored. */
    pausedUntil: string | null;
    urgency: NoticeLevel;
    delivery: DeliverySettings;
    /** No device of mine gets push; false also while that is not known. */
    noDevice: boolean;
  },
  now: number,
): Telling {
  const level = nudged(urgency, draft.nudge);
  const critical = level === 'critical' || (urgency === 'critical' && !draft.kept);
  const { on, reaching } = reachOf(draft, urgency, delivery, noDevice);
  if (on[0] === undefined) return 'noChannel';
  if (reaching.length === 0) return on.includes('push') ? 'noDevice' : { notSetUp: on[0] };
  const pauses = [
    subscriptionDraftOf(draft, pausedUntil, now).pausedUntil ?? null,
    critical ? null : delivery.pausedUntil,
  ]
    .filter((until) => until !== null)
    .filter((until) => Date.parse(until) > now)
    .sort((one, other) => Date.parse(other) - Date.parse(one));
  return pauses[0] === undefined ? 'on' : { pausedUntil: pauses[0] };
}

/** The least time between two notices of one name on one camera, whatever the filter's own is. */
export const NAME_BREAK_SECONDS = 300;
