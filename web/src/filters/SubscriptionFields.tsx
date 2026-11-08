import { useState } from 'react';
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
import {
  CRITICAL_KEEPS_ONE,
  CRITICAL_NOTE,
  LEVEL_WORDS,
  channelWords,
  useMyDelivery,
} from './SubscriptionForm';

/** The pause choices; `keep` leaves the pause as it is. */
const PAUSES = [
  { value: 'none', label: 'Not paused' },
  { value: '1', label: 'For 1 hour' },
  { value: '8', label: 'For 8 hours' },
  { value: '24', label: 'For 24 hours' },
  { value: '168', label: 'For 7 days' },
];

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
function breakWords(seconds: number): string {
  if (seconds % 3600 === 0) return seconds === 3600 ? '1 hour' : `${String(seconds / 3600)} hours`;
  if (seconds % 60 === 0) return `${String(seconds / 60)} min`;
  return `${String(seconds)} sec`;
}

function breakOptions(current: number | null) {
  const seconds =
    current === null || BREAKS.includes(current)
      ? BREAKS
      : [...BREAKS, current].sort((a, b) => a - b);
  return [
    { value: '', label: "Camera's default" },
    ...seconds.map((one) => ({ value: String(one), label: breakWords(one) })),
  ];
}

const untilWords = (at: string) =>
  `Paused until ${new Date(at).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })}`;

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
  const delivery = useMyDelivery(true);
  const available = delivery?.available ?? ['push', 'email'];
  const levelChannels = delivery?.channels[draft.level] ?? null;
  // The moment the fields were opened: the pause's words do not flicker as time passes.
  const [openedAt] = useState(() => Date.now());
  const pausedNow = pausedUntil !== null && Date.parse(pausedUntil) > openedAt;
  const asInSettings =
    levelChannels === null
      ? 'As in Settings'
      : `As in Settings (${levelChannels.length === 0 ? 'none' : levelChannels.map(channelWords).join(', ')})`;
  const put = (next: Partial<NotifyDraft>) => {
    onChange({ ...draft, ...next });
  };
  return (
    <>
      <SettingRow label="Urgency" info={CRITICAL_NOTE} error={errors.level}>
        {(ids) => (
          <Select
            id={ids.controlId}
            label="Urgency"
            hideLabel
            options={NOTICE_LEVELS.map((one) => ({ value: one, label: LEVEL_WORDS[one] }))}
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
        label="At most once every"
        info="The camera's default is its own break between notices."
        error={errors.breakSeconds}
      >
        {(ids) => (
          // Presets, the camera's default first, so the empty value reads whole.
          <Select
            id={ids.controlId}
            label="At most once every"
            hideLabel
            options={breakOptions(draft.breakSeconds)}
            value={draft.breakSeconds === null ? '' : String(draft.breakSeconds)}
            invalid={ids.invalid}
            onChange={(event) => {
              put({ breakSeconds: event.target.value === '' ? null : Number(event.target.value) });
            }}
          />
        )}
      </SettingRow>
      <SettingRow label="Pause" error={errors.pausedUntil}>
        {(ids) => (
          <Select
            id={ids.controlId}
            label="Pause"
            hideLabel
            options={[
              {
                value: 'keep',
                label: pausedNow ? untilWords(pausedUntil) : 'Not paused',
              },
              ...PAUSES.filter((one) => one.value !== 'none' || pausedNow),
            ]}
            value={draft.pause}
            invalid={ids.invalid}
            onChange={(event) => {
              put({ pause: event.target.value });
            }}
          />
        )}
      </SettingRow>
      <Collapsible title="More" variant="link" forceOpen={errors.channels !== undefined}>
        <SettingRow label="Channels" error={errors.channels}>
          {(ids) => (
            <Select
              id={ids.controlId}
              label="Channels"
              hideLabel
              options={[
                { value: 'settings', label: asInSettings },
                { value: 'custom', label: 'Custom for this filter' },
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
            label="Channels for this filter"
            items={available.map((channel) => {
              // A critical override keeps at least one channel: its last tick stays, and says why.
              const last =
                draft.level === 'critical' &&
                draft.channels.includes(channel) &&
                draft.channels.length === 1;
              return {
                id: channel,
                label: channelWords(channel),
                disabled: last,
                title: last ? CRITICAL_KEEPS_ONE : channelWords(channel),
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
