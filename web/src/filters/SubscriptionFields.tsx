import type { TFunction } from 'i18next';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  SUBSCRIPTION_BREAK_MAX_S,
  type FilterSubscription,
  type FilterSubscriptionDraft,
  type NoticeLevel,
  type SubscriptionChannel,
} from '../api/types';
import { CheckboxTree } from '../components/CheckboxTree';
import { Collapsible } from '../components/Collapsible';
import { Select } from '../components/Select';
import { SettingRow } from '../components/SettingRow';
import { useMyDelivery } from './SubscriptionForm';
import { channelName, levelLine, nudged, nudgeOptions } from './urgencyWords';

export { channelName, levelName } from './urgencyWords';

/** The pause choices, in hours from the save; `none` (not paused) and `keep` (as it is) besides. */
const PAUSE_HOURS = [1, 8, 24, 168];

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

/** The breaks offered, the camera's default first; a stored value off the list is kept as its own option. */
const BREAKS = [10, 30, 60, 300, 600, 1800, 3600].filter((one) => one <= SUBSCRIPTION_BREAK_MAX_S);

/** "10 sec", "5 min", "1 hour". */
function breakWords(t: TFunction, seconds: number): string {
  if (seconds % 3600 === 0) return t('filters.notify.breakHours', { count: seconds / 3600 });
  if (seconds % 60 === 0) return t('filters.notify.breakMinutes', { count: seconds / 60 });
  return t('filters.notify.breakSeconds', { count: seconds });
}

function breakOptions(t: TFunction, current: number | null) {
  const seconds =
    current === null || BREAKS.includes(current)
      ? BREAKS
      : [...BREAKS, current].sort((a, b) => a - b);
  return [
    { value: '', label: t('filters.notify.breakDefault') },
    ...seconds.map((one) => ({ value: String(one), label: breakWords(t, one) })),
  ];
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

/** "For 8 hours", "For 7 days". */
function pauseWords(t: TFunction, hours: number): string {
  return hours % 24 === 0 && hours > 24
    ? t('filters.notify.pauseForDays', { count: hours / 24 })
    : t('filters.notify.pauseForHours', { count: hours });
}

/**
 * A subscription's settings as rows under Notify me: At most once every, Pause,
 * and More: For me (one level louder or quieter than the filter's urgency, its level
 * said in one line with my channels) and its channels (as in Settings, or this filter's own).
 * Controlled: the editor's one Save writes them.
 */
export function SubscriptionFields({
  draft,
  urgency,
  mayGoQuieter = true,
  onChange,
  pausedUntil,
  errors,
}: {
  draft: NotifyDraft;
  /** The filter's urgency, which the nudge moves. */
  urgency: NoticeLevel;
  /** False for an administrator's mandatory subscription: never quieter than the filter. */
  mayGoQuieter?: boolean;
  onChange: (draft: NotifyDraft) => void;
  /** The pause as stored, for its words. */
  pausedUntil: string | null;
  /** The box's 422s, by field. */
  errors: Readonly<Record<string, string>>;
}) {
  const { t } = useTranslation('core');
  const delivery = useMyDelivery(true);
  const available = delivery?.available ?? ['push', 'email'];
  // The level my notices of it go at: the filter's urgency with my nudge.
  const level = nudged(urgency, draft.nudge);
  const levelChannels = delivery?.channels[level] ?? null;
  // The moment the fields were opened: the pause's words do not flicker as time passes.
  const [openedAt] = useState(() => Date.now());
  const asInSettings =
    levelChannels === null
      ? t('filters.notify.asInSettings')
      : levelChannels.length === 0
        ? t('filters.notify.asInSettingsNone')
        : t('filters.notify.asInSettingsNamed', {
            channels: levelChannels.map((one) => channelName(t, one)).join(', '),
          });
  const pausedNow = pausedUntilWords(t, pausedUntil, openedAt);
  const pausedWords = pausedNow ?? t('filters.notify.notPaused');
  const put = (next: Partial<NotifyDraft>) => {
    onChange({ ...draft, ...next });
  };
  return (
    <>
      <SettingRow
        kind="choice"
        summary={
          breakOptions(t, draft.breakSeconds).find(
            (option) =>
              option.value === (draft.breakSeconds === null ? '' : String(draft.breakSeconds)),
          )?.label ?? ''
        }
        label={t('filters.notify.breakLabel')}
        info={t('filters.notify.breakInfo')}
        error={errors.breakSeconds}
      >
        {(ids) => (
          // Presets, the camera's default first, so the empty value reads whole.
          <Select
            id={ids.controlId}
            label={t('filters.notify.breakLabel')}
            hideLabel
            options={breakOptions(t, draft.breakSeconds)}
            value={draft.breakSeconds === null ? '' : String(draft.breakSeconds)}
            invalid={ids.invalid}
            onChange={(event) => {
              put({ breakSeconds: event.target.value === '' ? null : Number(event.target.value) });
            }}
          />
        )}
      </SettingRow>
      <SettingRow
        kind="choice"
        summary={
          draft.pause === 'keep'
            ? pausedWords
            : draft.pause === 'none'
              ? t('filters.notify.notPaused')
              : pauseWords(t, Number(draft.pause))
        }
        label={t('filters.notify.pause')}
        error={errors.pausedUntil}
      >
        {(ids) => (
          <Select
            id={ids.controlId}
            label={t('filters.notify.pause')}
            hideLabel
            options={[
              { value: 'keep', label: pausedWords },
              ...(pausedNow ? [{ value: 'none', label: t('filters.notify.notPaused') }] : []),
              ...PAUSE_HOURS.map((hours) => ({
                value: String(hours),
                label: pauseWords(t, hours),
              })),
            ]}
            value={draft.pause}
            invalid={ids.invalid}
            onChange={(event) => {
              put({ pause: event.target.value });
            }}
          />
        )}
      </SettingRow>
      <Collapsible
        title={t('filters.notify.more')}
        variant="link"
        forceOpen={errors.channels !== undefined || errors.nudge !== undefined}
      >
        <SettingRow
          kind="choice"
          summary={
            nudgeOptions(t, draft.nudge, mayGoQuieter).find(
              (option) => option.value === String(draft.nudge),
            )?.label ?? ''
          }
          label={t('urgency.forMe')}
          info={`${t('urgency.forMeInfo')} ${t('filters.notify.criticalNote')}`}
          error={errors.nudge ?? errors.level}
          note={levelLine(
            t,
            level,
            delivery,
            urgency === 'critical' && level !== 'critical' && !draft.kept,
          )}
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label={t('urgency.forMe')}
              hideLabel
              options={nudgeOptions(t, draft.nudge, mayGoQuieter)}
              value={String(draft.nudge)}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(event) => {
                put({ nudge: Number(event.target.value), kept: false });
              }}
            />
          )}
        </SettingRow>
        <SettingRow
          kind="choice"
          summary={draft.custom ? t('filters.notify.custom') : asInSettings}
          label={t('filters.notify.channels')}
          error={errors.channels}
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label={t('filters.notify.channels')}
              hideLabel
              options={[
                { value: 'settings', label: asInSettings },
                { value: 'custom', label: t('filters.notify.custom') },
              ]}
              value={draft.custom ? 'custom' : 'settings'}
              invalid={ids.invalid}
              onChange={(event) => {
                put({ custom: event.target.value === 'custom' });
              }}
            />
          )}
        </SettingRow>
        {draft.custom && (
          <CheckboxTree
            label={t('filters.notify.channelsForFilter')}
            items={available.map((channel) => {
              // A critical override keeps at least one channel: its last tick stays, and says why.
              const last =
                level === 'critical' &&
                draft.channels.includes(channel) &&
                draft.channels.length === 1;
              return {
                id: channel,
                label: channelName(t, channel),
                disabled: last,
                title: last ? t('filters.notify.criticalKeepsOne') : channelName(t, channel),
              };
            })}
            checked={new Set(draft.channels)}
            onChange={(next) => {
              put({ channels: available.filter((channel) => next.has(channel)) });
            }}
          />
        )}
      </Collapsible>
    </>
  );
}
