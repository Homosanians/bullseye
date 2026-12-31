import { useContext, useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiContext } from '../api/context';
import {
  SUBSCRIPTION_BREAK_MAX_S,
  type DeliverySettings,
  type FilterSubscription,
  type FilterSubscriptionDraft,
  type NoticeLevel,
  type SubscriptionChannel,
} from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { DurationField } from '../components/DurationField';
import { Select } from '../components/Select';
import { Switch } from '../components/Switch';
import { errorsByPath, fieldErrorsOf, refusalWords } from './problems';
import { levelLine, nudged, nudgeOptions } from './urgencyWords';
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
/** Why the last channel of a critical override cannot be unticked. */
export const CRITICAL_KEEPS_ONE = 'Critical notices keep at least one channel.';

/** A channel's name in words: the known ones, and one added later by its name. */
export const channelWords = (channel: string) =>
  (CHANNEL_WORDS as Record<string, string | undefined>)[channel] ??
  channel.charAt(0).toUpperCase() + channel.slice(1);

const PAUSES = [
  { value: 'none', label: 'Not paused' },
  { value: '1', label: 'For 1 hour' },
  { value: '8', label: 'For 8 hours' },
  { value: '24', label: 'For 24 hours' },
  { value: '168', label: 'For 7 days' },
];

/**
 * "Critical", "Normal, custom: E-mail", "Important, paused": a subscription in a line. A filter's
 * own channels are always said (an override is visible).
 */
export function subscriptionWords(subscription: FilterSubscription, now = Date.now()): string {
  const custom = subscription.followsLevel
    ? ''
    : `, custom: ${subscription.channels.map(channelWords).join(' and ')}`;
  const paused =
    subscription.pausedUntil !== null && Date.parse(subscription.pausedUntil) > now
      ? ', paused'
      : '';
  return `${LEVEL_WORDS[subscription.level]}${custom}${paused}`;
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
  /** Whose Settings the channels follow: mine (read and named), or another user's (an admin's form). */
  whose?: 'mine' | 'theirs';
  /** The save button's words for a new one. */
  newLabel?: string;
  onCancel?: () => void;
}

/** My channels for each level and every channel the box has, once read; null before or without a box. */
export function useMyDelivery(enabled: boolean): DeliverySettings | null {
  return useDeliveryRead(enabled).settings;
}

/** The same, with whether it was read or refused: `settings` null once `read` is not known. */
export function useDeliveryRead(enabled: boolean): {
  settings: DeliverySettings | null;
  read: boolean;
} {
  const api = useContext(ApiContext);
  const [delivery, setDelivery] = useState<{ settings: DeliverySettings | null; read: boolean }>({
    settings: null,
    read: false,
  });
  useEffect(() => {
    if (!enabled || api === null) return;
    let current = true;
    api.getDelivery().then(
      (settings) => {
        if (current) setDelivery({ settings, read: true });
      },
      () => {
        if (current) setDelivery({ settings: null, read: true });
      },
    );
    return () => {
      current = false;
    };
  }, [api, enabled]);
  return delivery;
}

/**
 * A subscription's fields (urgency plus visible exceptions):
 * the level, its channels (as in Settings for the level, or custom for this filter, said either
 * way), "at most once every" (the break) and the pause. Quiet hours are the user's own, in
 * Settings: the subscription's stored ones are kept by the server, never edited here. One form for
 * Notify me, the Notifications tab and an administrator's for others.
 */
export function SubscriptionForm({
  value,
  onSave,
  onLeave,
  leaveLabel = 'Stop notifying me',
  note,
  pause = true,
  whose = 'mine',
  newLabel = 'Notify me',
  onCancel,
}: SubscriptionFormProps) {
  const { t } = useTranslation('core');
  const delivery = useMyDelivery(whose === 'mine');
  const available = delivery?.available ?? ['push', 'email'];
  const [custom, setCustom] = useState(value !== null && !value.followsLevel);
  const [channels, setChannels] = useState<string[]>(
    value !== null && !value.followsLevel ? value.channels : ['push'],
  );
  // The filter carries the urgency; this subscription only nudges it.
  const urgency: NoticeLevel = value?.urgency ?? 'normal';
  const [nudge, setNudge] = useState(value?.nudge ?? 0);
  const level = nudged(urgency, nudge);
  const line = whose === 'mine' ? levelLine(t, level, delivery) : null;
  const [breakSeconds, setBreakSeconds] = useState<number | null>(value?.breakSeconds ?? null);
  const [pauseChoice, setPauseChoice] = useState('keep');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [refusal, setRefusal] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [openedAt] = useState(() => Date.now());
  const pausedUntil = value?.pausedUntil ?? null;
  const pausedNow = pausedUntil !== null && Date.parse(pausedUntil) > openedAt;
  const levelChannels = delivery?.channels[level] ?? null;
  const asInSettings =
    whose === 'theirs'
      ? 'As in their Settings'
      : `As in Settings (${levelChannels === null ? '…' : levelChannels.length === 0 ? 'none' : levelChannels.map(channelWords).join(', ')})`;

  const toggle = (channel: string) => {
    setChannels((was) =>
      was.includes(channel) ? was.filter((one) => one !== channel) : [...was, channel],
    );
  };

  const save = () => {
    const draft: FilterSubscriptionDraft = {
      channels: custom ? (channels as SubscriptionChannel[]) : null,
      nudge,
      breakSeconds,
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
      <div className={styles.filtersField}>
        <Select
          label={t('urgency.forMe')}
          options={nudgeOptions(t, nudge, value?.policy !== 'mandatory')}
          value={String(nudge)}
          invalid={(errors.nudge ?? errors.level) !== undefined}
          onChange={(event) => {
            setNudge(Number(event.target.value));
          }}
        />
        {line !== null && <p className={styles.filtersNote}>{line}</p>}
        {level === 'critical' && <p className={styles.filtersNote}>{CRITICAL_NOTE}</p>}
        {(errors.nudge ?? errors.level) !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.nudge ?? errors.level}
          </p>
        )}
      </div>
      <fieldset className={styles.filtersFieldset}>
        <legend className={styles.filtersLegend}>Channels</legend>
        <Switch
          label="Custom for this filter"
          checked={custom}
          onChange={setCustom}
          invalid={errors.channels !== undefined}
        />
        {!custom && <p className={styles.filtersNote}>{asInSettings}</p>}
        {custom &&
          available.map((channel) => {
            const on = channels.includes(channel);
            // A critical override keeps at least one channel: its last tick stays, and says why.
            const last = level === 'critical' && on && channels.length === 1;
            return (
              <span key={channel} title={last ? CRITICAL_KEEPS_ONE : undefined}>
                <Checkbox
                  label={channelWords(channel)}
                  checked={on}
                  disabled={last}
                  onChange={() => {
                    toggle(channel);
                  }}
                />
              </span>
            );
          })}
        {errors.channels !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.channels}
          </p>
        )}
      </fieldset>
      <div className={styles.filtersField}>
        <DurationField
          label="At most once every"
          min={0}
          max={SUBSCRIPTION_BREAK_MAX_S}
          seconds={breakSeconds}
          emptyMeans="The camera's"
          invalid={errors.breakSeconds !== undefined}
          onChange={setBreakSeconds}
        />
        {errors.breakSeconds !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.breakSeconds}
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
        <Button
          variant="primary"
          disabled={custom && channels.length === 0}
          busy={busy}
          onClick={save}
        >
          {value === null ? newLabel : 'Save'}
        </Button>
        {onCancel !== undefined && <Button onClick={onCancel}>Cancel</Button>}
        {value !== null && value.mayLeave && onLeave !== undefined && (
          <Button
            variant="link"
            disabled={busy}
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
