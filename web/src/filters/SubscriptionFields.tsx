import type { TFunction } from 'i18next';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { SUBSCRIPTION_BREAK_MAX_S, type DeliverySettings, type NoticeLevel } from '../api/types';
import { CheckboxTree } from '../components/CheckboxTree';
import { Collapsible } from '../components/Collapsible';
import { Select } from '../components/Select';
import { SettingRow } from '../components/SettingRow';
import { NAME_BREAK_SECONDS, pausedUntilWords, type NotifyDraft } from './notifyDraft';
import { channelName, levelLine, nudged, nudgeOptions } from './urgencyWords';

export { channelName, levelName } from './urgencyWords';

/** The pause choices, in hours from the save; `none` (not paused) and `keep` (as it is) besides. */
const PAUSE_HOURS = [1, 8, 24, 168];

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
  lists = false,
  names = false,
  delivery,
  onChange,
  pausedUntil,
  errors,
}: {
  draft: NotifyDraft;
  /** The filter's urgency, which the nudge moves. */
  urgency: NoticeLevel;
  /** False for an administrator's mandatory subscription: never quieter than the filter. */
  mayGoQuieter?: boolean;
  /** The filter asks for lists, whose matches keep their list's break: said under this one. */
  lists?: boolean;
  /** The filter asks for names, each with a break of its own: said under a shorter one. */
  names?: boolean;
  /** My channels and hours in Settings; null until they are read. */
  delivery: DeliverySettings | null;
  onChange: (draft: NotifyDraft) => void;
  /** The pause as stored, for its words. */
  pausedUntil: string | null;
  /** The box's 422s, by field. */
  errors: Readonly<Record<string, string>>;
}) {
  const { t } = useTranslation('core');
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
  const breakNotes = [
    lists ? t('filters.notify.breakLists') : null,
    names && draft.breakSeconds !== null && draft.breakSeconds < NAME_BREAK_SECONDS
      ? t('filters.notify.breakNames')
      : null,
  ].filter((note) => note !== null);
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
        note={breakNotes.length > 0 ? breakNotes.join(' ') : undefined}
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
