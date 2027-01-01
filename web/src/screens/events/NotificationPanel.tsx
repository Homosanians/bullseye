import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import {
  NOTICE_LEVELS,
  SUBSCRIPTION_BREAK_MAX_S,
  type DeliverySettings,
  type FilterSubscription,
  type FilterSubscriptionDraft,
  type SubscriptionChannel,
} from '../../api/types';
import { Button, useConfirmation } from '../../components/Button';
import { CheckboxTree } from '../../components/CheckboxTree';
import { DurationField, formatDuration } from '../../components/DurationField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SidePanel } from '../../components/SidePanel';
import { Switch } from '../../components/Switch';
import { usePanelDocks } from '../../components/useMediaQuery';
import { useSaveFailures } from '../../components/saveFailure';
import { PanelRow, SwitchRow } from '../../filters/SettingRows';
import { CHANNEL_WORDS, CRITICAL_KEEPS_ONE, MAY_NOT_LEAVE } from '../../filters/SubscriptionForm';
import { asksFor } from '../../filters/filterDraft';
import { NAME_BREAK_SECONDS } from '../../filters/notifyDraft';
import { NoDeviceHint } from '../../filters/NoDeviceHint';
import { refusalWords } from '../../filters/problems';
import { useNoDevice } from '../../filters/useNoDevice';
import { filterHref } from './eventsAddress';
import {
  activityText,
  goingOf,
  isPaused,
  LEVEL_NAMES,
  systemTriggerOf,
  type NoticeRow,
} from './notificationRows';
import tab from './notificationsTab.module.css';

const HOUR_MS = 3_600_000;
/** A typed break is saved once the typing rests this long: one save, not one a keystroke. */
const BREAK_SAVE_MS = 600;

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

const channelList = (channels: readonly string[]) =>
  channels
    .map((channel) => (CHANNEL_WORDS as Record<string, string | undefined>)[channel] ?? channel)
    .join(', ');

/** The Channels row's value: "As in Settings (Push, E-mail)" or "Custom: E-mail". */
export function channelsValue(
  subscription: FilterSubscription,
  delivery: DeliverySettings | null,
): string {
  if (!subscription.followsLevel) return `Custom: ${channelList(subscription.channels)}`;
  const level = delivery?.channels[subscription.level];
  return level === undefined
    ? 'As in Settings'
    : `As in Settings (${level.length === 0 ? 'none' : channelList(level)})`;
}

/** The At most once every row's value: its own break, or the camera's ("1 min, the camera's"). */
export function breakValue(seconds: number | null, cameraBreak: number | null): string {
  if (seconds !== null) return seconds === 0 ? 'No break' : formatDuration(seconds);
  return cameraBreak === null ? "The camera's" : `${formatDuration(cameraBreak)}, the camera's`;
}

type Editing = 'level' | 'channels' | 'break' | null;

/**
 * One filter's panel (the approved mockup): the name, "3 today, last at 14:02"
 * under it, then calm label and value rows (Notify me, Urgency, Channels, At most once every);
 * a press on a row edits it in place and each change saves itself, a refused one marking its
 * control. Then "Send a test" and "Pause 1 h", two equal secondary buttons with their state on
 * themselves, and a plain "Edit the filter". Docked from 1230 px, over the page below it
 * (`usePanelDocks`).
 */
export function NotificationPanel({
  row,
  now,
  onSave,
  onFlip,
  onClose,
}: {
  row: NoticeRow;
  now: number;
  onSave: (draft: FilterSubscriptionDraft) => Promise<void>;
  onFlip: (on: boolean) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const docks = usePanelDocks();
  const tested = useConfirmation();
  const paused = useConfirmation();
  const failures = useSaveFailures();
  const [testing, setTesting] = useState(false);
  const [pausing, setPausing] = useState(false);
  const [editing, setEditing] = useState<Editing>(null);
  const [delivery, setDelivery] = useState<DeliverySettings | null>(null);
  const [cameraBreak, setCameraBreak] = useState<number | null>(null);
  /** A break that is typed and not sent yet: it goes as the typing stops, or as the panel closes. */
  const typedBreak = useRef<{ timer: ReturnType<typeof setTimeout>; send: () => void } | null>(
    null,
  );
  /** The saves on their way, one after the other, and what the last answered one stored. */
  const saves = useRef<{
    last: Promise<unknown>;
    count: number;
    stored: FilterSubscriptionDraft | null;
  }>({
    last: Promise.resolve(),
    count: 0,
    stored: null,
  });
  const { subscription, filter } = row;
  const pausedNow = subscription !== null && isPaused(subscription, now);
  const editable = systemTriggerOf(filter) === null;
  const locked = subscription !== null && !subscription.mayLeave;
  // Said of a row that is off too: the line stands over the switch, which must not move when pressed.
  const push = useNoDevice([goingOf(row)]);

  useEffect(() => {
    let live = true;
    api.getDelivery().then(
      (settings) => {
        if (live) setDelivery(settings);
      },
      () => undefined,
    );
    // The box's break between pushes about one camera: what an empty break means.
    api.getSettings().then(
      (settings) => {
        const value = settings.values.find((one) => one.path === 'notifications.break_time');
        if (live && typeof value?.value === 'number') setCameraBreak(value.value);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api]);
  useEffect(
    () => () => {
      if (typedBreak.current === null) return;
      clearTimeout(typedBreak.current.timer);
      typedBreak.current.send();
    },
    [],
  );

  /**
   * Saves one change; a refusal marks its control and the row shows the subscription as it was. A
   * save writes the whole subscription: it waits for the one before it, and builds on what that one stored.
   */
  const apply = (key: string, label: string, change: Partial<FilterSubscriptionDraft>) => {
    if (subscription === null) return Promise.resolve();
    const row = saves.current;
    const save = row.last
      .then(async () => {
        const draft = { ...(row.stored ?? draftOf(subscription, {})), ...change };
        await onSave(draft);
        row.stored = draft;
      })
      .finally(() => {
        row.count -= 1;
        if (row.count === 0) row.stored = null;
      });
    row.count += 1;
    row.last = save.catch(() => undefined);
    return save.then(
      () => {
        failures.succeed(key);
      },
      (failure: unknown) => {
        failures.fail(key, label, refusalWords(failure));
        throw failure;
      },
    );
  };

  const test = () => {
    if (subscription === null) return;
    setTesting(true);
    api.testSubscription(subscription.id).then(
      (answer) => {
        setTesting(false);
        if (answer.sent > 0) {
          failures.succeed('test');
          tested.confirm('Sent');
        } else failures.fail('test', 'Send a test', answer.problem ?? 'It was not sent.');
      },
      (failure: unknown) => {
        setTesting(false);
        failures.fail('test', 'Send a test', refusalWords(failure));
      },
    );
  };

  const pause = () => {
    if (subscription === null) return;
    setPausing(true);
    const until = pausedNow ? null : new Date(Date.now() + HOUR_MS).toISOString();
    apply('pause', 'Pause 1 h', { pausedUntil: until }).then(
      () => {
        setPausing(false);
        paused.confirm(until === null ? 'Resumed' : 'Paused');
      },
      () => {
        setPausing(false);
      },
    );
  };

  const toggle = (which: Editing) => {
    setEditing((was) => (was === which ? null : which));
  };

  const levelChannels = (subscription !== null && delivery?.channels[subscription.level]) || [];
  const available = (delivery?.available ?? ['push', 'email']) as SubscriptionChannel[];

  return (
    <SidePanel title={row.name} mode={docks ? 'docked' : 'modal'} onClose={onClose}>
      <div className={tab.panel}>
        <p className={tab.panelActivity}>{activityText(row.activity, now)}</p>
        {/* Docked, the list beside it says so already. */}
        {!docks && <NoDeviceHint lack={push.lack} />}
        <ul className={tab.list} aria-label="How it notifies me">
          <li className={tab.item}>
            <SwitchRow
              label="Notify me"
              checked={subscription !== null}
              disabled={locked}
              title={locked ? MAY_NOT_LEAVE : undefined}
              onChange={onFlip}
            />
          </li>
          {subscription !== null && (
            <>
              <li className={tab.item}>
                <PanelRow
                  label="Urgency"
                  value={LEVEL_NAMES[subscription.level]}
                  expanded={editing === 'level'}
                  onOpen={() => {
                    toggle('level');
                  }}
                />
                {editing === 'level' && (
                  <div className={tab.panelEditor}>
                    <SegmentedControl
                      label="Urgency"
                      fill
                      options={NOTICE_LEVELS.map((one) => ({
                        value: one,
                        label: LEVEL_NAMES[one],
                      }))}
                      value={subscription.level}
                      saveFailure={failures.of('level')}
                      onChange={(level) => {
                        void apply('level', 'Urgency', { level }).catch(() => undefined);
                      }}
                    />
                  </div>
                )}
              </li>
              <li className={tab.item}>
                <PanelRow
                  label="Channels"
                  value={channelsValue(subscription, delivery)}
                  expanded={editing === 'channels'}
                  onOpen={() => {
                    toggle('channels');
                  }}
                />
                {editing === 'channels' && (
                  <div className={tab.panelEditor}>
                    <Switch
                      label="Custom for this filter"
                      checked={!subscription.followsLevel}
                      saveFailure={failures.of('channels')}
                      onChange={(custom) => {
                        const own = levelChannels.length > 0 ? levelChannels : ['push'];
                        void apply('channels', 'Channels', {
                          channels: custom ? (own as SubscriptionChannel[]) : null,
                        }).catch(() => undefined);
                      }}
                    />
                    {!subscription.followsLevel && (
                      <CheckboxTree
                        label="Channels"
                        items={available.map((channel) => {
                          // An override keeps one channel; a critical one says why.
                          const last =
                            subscription.channels.includes(channel) &&
                            subscription.channels.length === 1;
                          return {
                            id: channel,
                            label: CHANNEL_WORDS[channel],
                            disabled: last,
                            title:
                              last && subscription.level === 'critical'
                                ? CRITICAL_KEEPS_ONE
                                : undefined,
                          };
                        })}
                        checked={new Set(subscription.channels)}
                        onChange={(next) => {
                          const kept = subscription.channels.filter((one) => next.has(one));
                          const added = available.filter(
                            (one) => next.has(one) && !subscription.channels.includes(one),
                          );
                          void apply('channels', 'Channels', {
                            channels: [...kept, ...added],
                          }).catch(() => undefined);
                        }}
                      />
                    )}
                  </div>
                )}
              </li>
              <li className={tab.item}>
                <PanelRow
                  label="At most once every"
                  value={breakValue(subscription.breakSeconds, cameraBreak)}
                  expanded={editing === 'break'}
                  onOpen={() => {
                    toggle('break');
                  }}
                />
                {editing === 'break' && (
                  <div className={tab.panelEditor}>
                    <DurationField
                      label="At most once every"
                      min={0}
                      max={SUBSCRIPTION_BREAK_MAX_S}
                      seconds={subscription.breakSeconds ?? cameraBreak}
                      invalid={failures.of('break') !== null}
                      onChange={(seconds) => {
                        if (typedBreak.current !== null) clearTimeout(typedBreak.current.timer);
                        const send = () => {
                          typedBreak.current = null;
                          void apply('break', 'At most once every', {
                            breakSeconds: seconds,
                          }).catch(() => undefined);
                        };
                        typedBreak.current = { timer: setTimeout(send, BREAK_SAVE_MS), send };
                      }}
                    />
                    {asksFor('list_match', filter.conditions?.all ?? []) && (
                      <p className={tab.panelActivity}>{t('filters.notify.breakLists')}</p>
                    )}
                    {asksFor('identity_match', filter.conditions?.all ?? []) &&
                      (subscription.breakSeconds ?? cameraBreak ?? NAME_BREAK_SECONDS) <
                        NAME_BREAK_SECONDS && (
                        <p className={tab.panelActivity}>{t('filters.notify.breakNames')}</p>
                      )}
                  </div>
                )}
              </li>
            </>
          )}
        </ul>
        {subscription !== null && (
          <div className={tab.panelActions}>
            {/* eslint-disable-next-line bullseye/saving-fields -- Each change saves itself, one save after the other. */}
            <Button
              variant="secondary"
              busy={testing}
              confirmed={tested.confirmed}
              saveFailure={failures.of('test')}
              onClick={test}
            >
              Send a test
            </Button>
            <Button
              variant="secondary"
              busy={pausing}
              confirmed={paused.confirmed}
              saveFailure={failures.of('pause')}
              onClick={pause}
            >
              {pausedNow ? 'Resume' : 'Pause 1 h'}
            </Button>
          </div>
        )}
        {editable && (
          <a className={tab.panelLink} href={filterHref(filter.id)}>
            Edit the filter
          </a>
        )}
        {failures.announcer}
      </div>
    </SidePanel>
  );
}
