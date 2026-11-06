import { useState, type ReactNode } from 'react';
import {
  NOTICE_LEVELS,
  SUBSCRIPTION_BREAK_MAX_S,
  type FilterSubscription,
  type FilterSubscriptionDraft,
  type NoticeLevel,
  type SubscriptionChannel,
  type WeekSchedule,
} from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { InfoTip } from '../components/InfoTip';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { Switch } from '../components/Switch';
import { ALL_WEEK, WeekScheduleField } from '../components/WeekScheduleField';
import { errorsByPath, fieldErrorsOf, refusalWords } from './problems';
import styles from './filters.module.css';

export const LEVEL_WORDS: Record<NoticeLevel, string> = {
  normal: 'Normal',
  important: 'Important',
  critical: 'Critical',
};
export const CHANNEL_WORDS: Record<SubscriptionChannel, string> = { push: 'Push', email: 'E-mail' };
/** The owner's model: a browser has no critical mode. */
export const CRITICAL_NOTE = 'Critical arrives as important in the browser.';
export const MAY_NOT_LEAVE = 'An administrator set this subscription and it may not be left.';

const PAUSES = [
  { value: 'none', label: 'Not paused' },
  { value: '1', label: 'For 1 hour' },
  { value: '8', label: 'For 8 hours' },
  { value: '24', label: 'For 24 hours' },
  { value: '168', label: 'For 7 days' },
];

/** "Push, critical", "E-mail, normal, paused": a subscription in a line. */
export function subscriptionWords(subscription: FilterSubscription, now = Date.now()): string {
  const channels = subscription.channels.map((one) => CHANNEL_WORDS[one]).join(' and ');
  const paused =
    subscription.pausedUntil !== null && Date.parse(subscription.pausedUntil) > now
      ? ', paused'
      : '';
  return `${channels}, ${LEVEL_WORDS[subscription.level].toLowerCase()}${paused}`;
}

export interface SubscriptionFormProps {
  /** The subscription as it is, or null for a new one. */
  value: FilterSubscription | null;
  /** Writes it; throws the server's refusal (422 at its fields). */
  onSave: (draft: FilterSubscriptionDraft) => Promise<void>;
  /** Leaves (or removes) it; absent where it cannot be. */
  onLeave?: () => Promise<void>;
  /** The leave button's words: "Stop notifying me", "Remove". */
  leaveLabel?: string;
  /** Who set it, said above the fields ("Set by an administrator"). */
  note?: ReactNode;
  /** Pause until: a user's own pause; an admin setting it for someone has none. */
  pause?: boolean;
  /** The save button's words for a new one. */
  newLabel?: string;
  onCancel?: () => void;
}

/**
 * A subscription's fields (R4): channels, level, break, quiet hours and pause, with
 * Save and Leave. One form for "Notify me", My subscriptions and an administrator's for others.
 */
export function SubscriptionForm({
  value,
  onSave,
  onLeave,
  leaveLabel = 'Stop notifying me',
  note,
  pause = true,
  newLabel = 'Notify me',
  onCancel,
}: SubscriptionFormProps) {
  const [channels, setChannels] = useState<SubscriptionChannel[]>(value?.channels ?? ['push']);
  const [level, setLevel] = useState<NoticeLevel>(value?.level ?? 'normal');
  const [breakText, setBreakText] = useState(
    value?.breakSeconds === null || value === null ? '' : String(value.breakSeconds),
  );
  const [quiet, setQuiet] = useState<WeekSchedule | null>(value?.quietHours ?? null);
  const [pauseChoice, setPauseChoice] = useState('keep');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [refusal, setRefusal] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [openedAt] = useState(() => Date.now());
  const pausedUntil = value?.pausedUntil ?? null;
  const pausedNow = pausedUntil !== null && Date.parse(pausedUntil) > openedAt;

  const toggle = (channel: SubscriptionChannel) => {
    setChannels((was) =>
      was.includes(channel) ? was.filter((one) => one !== channel) : [...was, channel],
    );
  };

  const save = () => {
    const breakSeconds = breakText.trim() === '' ? null : Number(breakText);
    const draft: FilterSubscriptionDraft = {
      channels,
      level,
      breakSeconds: breakSeconds !== null && Number.isFinite(breakSeconds) ? breakSeconds : null,
      quietHours: quiet,
      ...(pause
        ? {
            pausedUntil:
              pauseChoice === 'keep'
                ? pausedUntil
                : pauseChoice === 'none'
                  ? null
                  : new Date(Date.now() + Number(pauseChoice) * 3_600_000).toISOString(),
          }
        : {}),
    };
    setBusy(true);
    setErrors({});
    setRefusal(null);
    onSave(draft).then(
      () => {
        setBusy(false);
      },
      (failure: unknown) => {
        setBusy(false);
        const fields = fieldErrorsOf(failure);
        if (fields.length > 0) setErrors(errorsByPath(fields));
        else setRefusal(refusalWords(failure));
      },
    );
  };

  return (
    <div className={styles.filtersForm}>
      {note !== undefined && <p className={styles.filtersNote}>{note}</p>}
      <fieldset className={styles.filtersFieldset}>
        <legend className={styles.filtersLegend}>Channels</legend>
        {(['push', 'email'] as const).map((channel) => (
          <Checkbox
            key={channel}
            label={CHANNEL_WORDS[channel]}
            checked={channels.includes(channel)}
            onChange={() => {
              toggle(channel);
            }}
          />
        ))}
        {errors.channels !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.channels}
          </p>
        )}
      </fieldset>
      <div className={styles.filtersField}>
        <SegmentedControl
          label="Level"
          fill
          options={NOTICE_LEVELS.map((one) => ({ value: one, label: LEVEL_WORDS[one] }))}
          value={level}
          invalid={errors.level !== undefined}
          onChange={setLevel}
        />
        {level === 'critical' && <p className={styles.filtersNote}>{CRITICAL_NOTE}</p>}
        {errors.level !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.level}
          </p>
        )}
      </div>
      <div className={styles.filtersField}>
        <NumberField
          label="Break between notices"
          unit="s"
          min={0}
          max={SUBSCRIPTION_BREAK_MAX_S}
          step={1}
          placeholder="The camera's"
          value={breakText}
          invalid={errors.breakSeconds !== undefined}
          onChange={setBreakText}
        />
        {errors.breakSeconds !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.breakSeconds}
          </p>
        )}
      </div>
      <div className={styles.filtersField}>
        <Switch
          label="Quiet hours"
          after={
            <InfoTip about="Quiet hours">The hours marked are quiet: no notice is sent.</InfoTip>
          }
          checked={quiet !== null}
          onChange={(on) => {
            setQuiet(on ? ALL_WEEK.map(() => '0'.repeat(24)) : null);
          }}
        />
        {quiet !== null && (
          <>
            <WeekScheduleField value={quiet} onChange={setQuiet} />
          </>
        )}
        {errors.quietHours !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.quietHours}
          </p>
        )}
      </div>
      {pause && (
        <div className={styles.filtersField}>
          <Select
            label="Pause"
            options={[
              {
                value: 'keep',
                label: pausedNow
                  ? `Paused until ${new Date(pausedUntil).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })}`
                  : 'Not paused',
              },
              ...PAUSES.filter((one) => one.value !== 'none' || pausedNow),
            ]}
            value={pauseChoice}
            onChange={(event) => {
              setPauseChoice(event.target.value);
            }}
          />
          {errors.pausedUntil !== undefined && (
            <p role="alert" className={styles.filtersError}>
              {errors.pausedUntil}
            </p>
          )}
        </div>
      )}
      {refusal !== null && (
        <p role="alert" className={styles.filtersError}>
          {refusal}
        </p>
      )}
      <div className={styles.filtersActions}>
        <Button variant="primary" disabled={busy || channels.length === 0} onClick={save}>
          {value === null ? newLabel : 'Save'}
        </Button>
        {onCancel !== undefined && <Button onClick={onCancel}>Cancel</Button>}
        {value !== null && onLeave !== undefined && (
          <Button
            variant="link"
            disabled={busy || !value.mayLeave}
            title={value.mayLeave ? undefined : MAY_NOT_LEAVE}
            onClick={() => {
              setBusy(true);
              onLeave().then(
                () => {
                  setBusy(false);
                },
                (failure: unknown) => {
                  setBusy(false);
                  setRefusal(refusalWords(failure));
                },
              );
            }}
          >
            {leaveLabel}
          </Button>
        )}
      </div>
      {value !== null && !value.mayLeave && onLeave !== undefined && (
        <p className={styles.filtersNote}>{MAY_NOT_LEAVE}</p>
      )}
    </div>
  );
}
