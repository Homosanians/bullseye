import type { TFunction } from 'i18next';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  NOTICE_LEVELS,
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

/** The pause choices, in hours from the save; `none` (not paused) and `keep` (as it is) besides. */
const PAUSE_HOURS = [1, 8, 24, 168];

/** A subscription as the editor holds it until Save: the level, the break, the pause, the channels. */
export interface NotifyDraft {
  level: NoticeLevel;
  breakSeconds: number | null;
  /** `keep` (as it is), `none` (not paused) or hours from the save. */
  pause: string;
  /** False: the level's channels in Settings; true: `channels`, this filter's own. */
  custom: boolean;
  channels: string[];
}

/** What turning Notify me on starts with: normal, by the level's channels in Settings. */
export const NEW_NOTIFY: NotifyDraft = {
  level: 'normal',
  breakSeconds: null,
  pause: 'keep',
  custom: false,
  channels: ['push'],
};

export function notifyDraftOf(subscription: FilterSubscription | null): NotifyDraft {
  if (subscription === null) return NEW_NOTIFY;
  return {
    level: subscription.level,
    breakSeconds: subscription.breakSeconds,
    pause: 'keep',
    custom: !subscription.followsLevel,
    channels: subscription.followsLevel ? ['push'] : [...subscription.channels],
  };
}

export const sameNotify = (a: NotifyDraft, b: NotifyDraft) =>
  a.level === b.level &&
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
    level: draft.level,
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

/** "For 8 hours", "For 7 days". */
function pauseWords(t: TFunction, hours: number): string {
  return hours % 24 === 0 && hours > 24
    ? t('filters.notify.pauseForDays', { count: hours / 24 })
    : t('filters.notify.pauseForHours', { count: hours });
}

/** A channel's name: the known ones from the catalog, one added later by its own name. */
export function channelName(t: TFunction, channel: string): string {
  if (channel === 'push') return t('filters.notify.channel.push');
  if (channel === 'email') return t('filters.notify.channel.email');
  return channel.charAt(0).toUpperCase() + channel.slice(1);
}

/** Normal, Important, Critical. */
export function levelName(t: TFunction, level: NoticeLevel): string {
  if (level === 'critical') return t('filters.notify.level.critical');
  if (level === 'important') return t('filters.notify.level.important');
  return t('filters.notify.level.normal');
}

/**
 * A subscription's settings as rows under Notify me: Urgency, At most once
 * every, Pause, and More (its channels: as in Settings, or this filter's own). Controlled: the
 * editor's one Save writes them.
 */
export function SubscriptionFields({
  draft,
  onChange,
  pausedUntil,
  errors,
}: {
  draft: NotifyDraft;
  onChange: (draft: NotifyDraft) => void;
  /** The pause as stored, for its words. */
  pausedUntil: string | null;
  /** The box's 422s, by field. */
  errors: Readonly<Record<string, string>>;
}) {
  const { t } = useTranslation('core');
  const delivery = useMyDelivery(true);
  const available = delivery?.available ?? ['push', 'email'];
  const levelChannels = delivery?.channels[draft.level] ?? null;
  // The moment the fields were opened: the pause's words do not flicker as time passes.
  const [openedAt] = useState(() => Date.now());
  const pausedNow = pausedUntil !== null && Date.parse(pausedUntil) > openedAt;
  const asInSettings =
    levelChannels === null
      ? t('filters.notify.asInSettings')
      : levelChannels.length === 0
        ? t('filters.notify.asInSettingsNone')
        : t('filters.notify.asInSettingsNamed', {
            channels: levelChannels.map((one) => channelName(t, one)).join(', '),
          });
  const pausedWords = pausedNow
    ? t('filters.notify.pausedUntil', {
        until: new Date(pausedUntil).toLocaleString('en-GB', {
          dateStyle: 'medium',
          timeStyle: 'short',
        }),
      })
    : t('filters.notify.notPaused');
  const put = (next: Partial<NotifyDraft>) => {
    onChange({ ...draft, ...next });
  };
  return (
    <>
      <SettingRow
        label={t('filters.notify.urgency')}
        info={t('filters.notify.criticalNote')}
        error={errors.level}
      >
        {(ids) => (
          <Select
            id={ids.controlId}
            label={t('filters.notify.urgency')}
            hideLabel
            options={NOTICE_LEVELS.map((one) => ({ value: one, label: levelName(t, one) }))}
            value={draft.level}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(event) => {
              put({ level: event.target.value as NoticeLevel });
            }}
          />
        )}
      </SettingRow>
      <SettingRow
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
      <SettingRow label={t('filters.notify.pause')} error={errors.pausedUntil}>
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
        forceOpen={errors.channels !== undefined}
      >
        <SettingRow label={t('filters.notify.channels')} error={errors.channels}>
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
                draft.level === 'critical' &&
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
