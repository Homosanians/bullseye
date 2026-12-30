// What a subscription is while it is edited, and its words. Apart from the fields that draw it, so that
// what only reads or sends a subscription does not load the form with it.
import type { TFunction } from 'i18next';
import type {
  FilterSubscription,
  FilterSubscriptionDraft,
  SubscriptionChannel,
} from '../api/types';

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
  return t('filters.notify.pausedUntil', {
    until: new Date(pausedUntil).toLocaleString('en-GB', {
      dateStyle: 'medium',
      timeStyle: 'short',
    }),
  });
}
