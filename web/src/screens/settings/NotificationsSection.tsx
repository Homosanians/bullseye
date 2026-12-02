import { Smartphone } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { PushDevice } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button, useConfirmation } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { refusalWords } from '../../filters/problems';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Callout } from '../../components/Callout';
import { EmptyState } from '../../components/EmptyState';
import { Status } from '../../components/Status';
import { TextInput } from '../../components/TextInput';
import {
  deviceLabel,
  pushState,
  removeDevice,
  thisDeviceId,
  turnOffPush,
  turnOnPush,
  type PushState,
} from '../../push/pushSetup';
import { describeError, type ErrorMessage } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { deviceFacts, docsLink, PUSH_DOCS_URL, PUSH_REASONS } from './deliveryText';
import { DurationSetting, NumberSetting, type Layer } from './fields';
import { MailServerCard } from './MailServerCard';
import styles from './notifications.module.css';
import type { SettingsScope } from './useSettingsScope';

const messageOf = (error: unknown): string => {
  const { title, detail }: ErrorMessage = describeError(error);
  return detail ? `${title}. ${detail}` : title;
};

/**
 * Why push cannot work here: the short line, then its details in the info
 * callout, with the docs or a Try again. Nothing for a state push works in.
 */
export function PushUnavailable({
  state,
  onRetry,
  docsUrl = PUSH_DOCS_URL,
}: {
  state: PushState;
  onRetry: () => void;
  /** The docs' Push notifications address; its link shows only when it is a real one. */
  docsUrl?: string;
}) {
  const docs = docsLink(docsUrl);
  const reason = PUSH_REASONS[state];
  if (reason === undefined) return null;
  return (
    <>
      <p className={styles.reasonLine}>{reason.line}</p>
      <Callout
        tone="info"
        action={
          state === 'failed' ? (
            <Button variant="link" className={styles.action} onClick={onRetry}>
              Try again
            </Button>
          ) : reason.docs && docs !== null ? (
            <a href={docs} target="_blank" rel="noreferrer">
              Read the docs: Push notifications
            </a>
          ) : undefined
        }
      >
        {reason.details.join(' ')}
      </Callout>
    </>
  );
}

/**
 * One of my devices: its name (renamed in place), a warning badge while pushes do not get
 * through, a muted line with when it was added and last sent to, and Send a test, Rename and
 * Remove. The test's state is on its button (busy, "Sent", or the refusal's ring and reason).
 */
function DeviceRow({
  device,
  busy,
  onRemove,
  onRenamed,
  onTested,
}: {
  device: PushDevice;
  busy: boolean;
  onRemove: () => void;
  onRenamed: (device: PushDevice) => void;
  /** The device after its test: as it is now, or null when the push service said it is gone. */
  onTested: (device: PushDevice | null) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const tested = useConfirmation();
  const failures = useSaveFailures();
  const [testing, setTesting] = useState(false);
  const [draft, setDraft] = useState<string | null>(null);
  const [refused, setRefused] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const editing = draft !== null;
  const mine = device.id === thisDeviceId();
  useEffect(() => {
    if (editing) input.current?.focus();
  }, [editing]);

  const commit = async () => {
    if (draft === null) return;
    const label = draft.trim();
    if (label === '' || label === device.label) {
      setDraft(null);
      setRefused(false);
      return;
    }
    try {
      onRenamed(await api.renamePushDevice(device.id, label));
      setDraft(null);
      setRefused(false);
    } catch {
      // The owner's rule for a control that saves itself: back to what was kept, marked.
      setDraft(device.label);
      setRefused(true);
    }
  };

  const test = () => {
    setTesting(true);
    const label = t('pushDevices.sendTest');
    api.testPushDevice(device.id).then(
      (answer) => {
        setTesting(false);
        if (answer.sent) {
          failures.succeed('test');
          tested.confirm(t('pushDevices.sent'));
        } else failures.fail('test', label, answer.problem ?? t('pushDevices.notSent'));
        onTested(answer.device);
      },
      (failure: unknown) => {
        setTesting(false);
        failures.fail('test', label, refusalWords(failure));
      },
    );
  };

  return (
    <li className={styles.device}>
      <div className={styles.deviceText}>
        {editing ? (
          <TextInput
            ref={input}
            label={`Name of ${device.label}`}
            hideLabel
            compact
            value={draft}
            maxLength={100}
            invalid={refused}
            onChange={(event) => {
              setDraft(event.target.value);
            }}
            onBlur={() => {
              void commit();
            }}
            onKeyDown={(event) => {
              if (event.key === 'Enter') void commit();
              if (event.key === 'Escape') {
                setDraft(null);
                setRefused(false);
              }
            }}
          />
        ) : (
          <span className={styles.deviceNameLine}>
            <span className={styles.deviceName}>
              {device.label}
              {mine ? ' (this device)' : ''}
            </span>
            {device.failing && (
              <Badge variant="subtle" tone="warning">
                Not getting through
              </Badge>
            )}
          </span>
        )}
        <span className={styles.deviceFacts}>{deviceFacts(device)}</span>
      </div>
      <div className={styles.deviceActions}>
        {!editing && (
          <Button
            variant="link"
            className={styles.action}
            disabled={busy}
            busy={testing}
            confirmed={tested.confirmed}
            saveFailure={failures.of('test')}
            aria-label={t('pushDevices.sendTestTo', { device: device.label })}
            onClick={test}
          >
            {t('pushDevices.sendTest')}
          </Button>
        )}
        {!editing && (
          <Button
            variant="link"
            className={styles.action}
            disabled={busy}
            aria-label={`Rename ${device.label}`}
            onClick={() => {
              setDraft(device.label);
            }}
          >
            Rename
          </Button>
        )}
        <Button
          variant="linkDanger"
          className={styles.action}
          disabled={busy}
          aria-label={`Remove ${device.label}`}
          onClick={onRemove}
        >
          Remove
        </Button>
        {failures.announcer}
      </div>
    </li>
  );
}

/**
 * Push for the signed-in person: whether this browser gets it (and, when it cannot, why), every
 * device they have, and the ways to turn it on or off and test it. One state for Preferences' two
 * homes of it: the push row of This device and the list of Your devices (Account).
 */
export function usePushDevices() {
  const api = useApi();
  const [state, setState] = useState<PushState | null>(null);
  const [devices, setDevices] = useState<PushDevice[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<string | null>(null);
  const [contactSet, setContactSet] = useState(true);
  /** A device the push service says is gone, removed by its test: said at the card, as it left. */
  const [removed, setRemoved] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    void pushState().then((next) => {
      if (current) setState(next);
    });
    // Only a warning: when it cannot be read, nothing is said.
    api.pushContactSet().then(
      (set) => {
        if (current) setContactSet(set);
      },
      () => undefined,
    );
    api.listPushDevices().then(
      (list) => {
        if (current) setDevices(list);
      },
      (failure: unknown) => {
        if (current) {
          setDevices([]);
          setError(messageOf(failure));
        }
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  const mine = devices?.find((device) => device.id === thisDeviceId()) ?? null;

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      await action();
    } catch (failure) {
      setError(
        failure instanceof Error && !('problem' in failure) ? failure.message : messageOf(failure),
      );
    } finally {
      setBusy(false);
    }
  }

  const turnOn = () =>
    run(async () => {
      const device = await turnOnPush(api, deviceLabel(navigator.userAgent));
      setDevices((list) => [...(list ?? []).filter((one) => one.id !== device.id), device]);
      setState('on');
    });

  const turnOff = (device: PushDevice) =>
    run(async () => {
      if (device.id === thisDeviceId()) {
        await turnOffPush(api, device);
        setState('off');
      } else {
        await removeDevice(api, device.id);
      }
      setDevices((list) => (list ?? []).filter((one) => one.id !== device.id));
    });

  const sendTest = () =>
    run(async () => {
      const answer = await api.testNotification('push');
      setResult(
        answer.problem ??
          (answer.failed > 0
            ? `The test reached ${answer.sent.toString()} and failed on ${answer.failed.toString()}.`
            : `The test was sent to ${answer.sent.toString()} ${answer.sent === 1 ? 'device' : 'devices'}.`),
      );
      // The box removes a device the push service keeps refusing; the list shows what is left.
      if (answer.failed > 0) {
        // Only a refresh: when it fails, the old list stays and the test's answer is still told.
        await api.listPushDevices().then(setDevices, () => undefined);
      }
    });

  const retry = () => {
    setState(null);
    void pushState().then(setState);
  };

  return {
    state,
    devices,
    mine,
    busy,
    error,
    result,
    contactSet,
    removed,
    setDevices,
    setRemoved,
    turnOn,
    turnOff,
    sendTest,
    retry,
  };
}

export type PushDevices = ReturnType<typeof usePushDevices>;

/**
 * This device's push (Preferences › This device): whether this browser gets it and, when it cannot,
 * why, in a short line and a callout; the way to turn it on or off and test it.
 */
export function PushThisDeviceCard({ push }: { push: PushDevices }) {
  const { state, mine, busy, contactSet, result, error, turnOn, turnOff, sendTest, retry } = push;
  return (
    <SettingGroup title="Notifications">
      {!contactSet && (
        <Callout tone="warning">
          iPhones, iPads and Macs get no push until an admin has an e-mail address.
        </Callout>
      )}
      <SettingRow label="Push notifications" labelFor="group">
        <div className={styles.body} style={{ padding: 0 }}>
          {/* Nothing while the browser is asked (README rule 24). */}
          {state !== null && <PushUnavailable state={state} onRetry={retry} />}
          {(state === 'off' || state === 'on') && (
            <div className={styles.actions}>
              {mine !== null && state === 'on' ? (
                <>
                  <Button
                    variant="link"
                    className={styles.action}
                    disabled={busy}
                    onClick={() => {
                      void turnOff(mine);
                    }}
                  >
                    Turn off
                  </Button>
                  <Button
                    variant="link"
                    className={styles.action}
                    disabled={busy}
                    onClick={() => {
                      void sendTest();
                    }}
                  >
                    Send a test
                  </Button>
                </>
              ) : (
                <Button
                  variant="link"
                  className={styles.action}
                  disabled={busy}
                  onClick={() => {
                    void turnOn();
                  }}
                >
                  Turn on push on this device
                </Button>
              )}
            </div>
          )}
          <Status>{result}</Status>
          <ErrorAlert>{error}</ErrorAlert>
        </div>
      </SettingRow>
    </SettingGroup>
  );
}

/** Every device the person gets push on, each named by them: Your devices' card, or its sheet on a phone. */
export function YourDevicesList({ push }: { push: PushDevices }) {
  const { t } = useTranslation('core');
  const { devices, busy, removed, setDevices, setRemoved, turnOff } = push;
  return (
    <>
      {devices !== null && devices.length === 0 && (
        <EmptyState icon={Smartphone}>No device gets push yet</EmptyState>
      )}
      {devices !== null && devices.length > 0 && (
        <ul className={styles.devices}>
          {devices.map((device) => (
            <DeviceRow
              key={device.id}
              device={device}
              busy={busy}
              onRemove={() => {
                void turnOff(device);
              }}
              onRenamed={(named) => {
                setDevices((list) =>
                  (list ?? []).map((one) => (one.id === named.id ? named : one)),
                );
              }}
              onTested={(after) => {
                // As the box has it now: the warning cleared when it got through, gone when removed.
                setRemoved(
                  after === null ? t('pushDevices.removed', { device: device.label }) : null,
                );
                setDevices((list) =>
                  after === null
                    ? (list ?? []).filter((one) => one.id !== device.id)
                    : (list ?? []).map((one) => (one.id === after.id ? after : one)),
                );
              }}
            />
          ))}
        </ul>
      )}
      <ErrorAlert>{removed}</ErrorAlert>
    </>
  );
}

/** Your devices (Preferences › Account), as a card of its own on a wider screen. */
export function YourDevicesCard({ push }: { push: PushDevices }) {
  return (
    <SettingGroup title="Your devices">
      <YourDevicesList push={push} />
    </SettingGroup>
  );
}

/** Both push cards on one state: this device's push and the list of the person's devices. */
export function PushDevicesCard() {
  const push = usePushDevices();
  return (
    <>
      <PushThisDeviceCard push={push} />
      <YourDevicesCard push={push} />
    </>
  );
}

/**
 * For admins: when a camera's stream counts as down or as dropping, how much missing recording is a
 * problem, and how problems merge (`health.*`). The two settings about cameras going down together
 * are about the whole box, so a camera's own layer shows only the other five. Each row's (i) is the
 * server's description of its setting.
 */
export function HealthThresholdsCard({
  scope,
  layer = 'global',
}: {
  scope: SettingsScope;
  layer?: Layer;
}) {
  const { t } = useTranslation('core');
  const { isAdmin } = usePermissions();
  if (!isAdmin) return null;
  return (
    <SettingGroup title={t('healthThresholds.title')}>
      <DurationSetting
        scope={scope}
        layer={layer}
        path="health.stream_down_after"
        label={t('healthThresholds.streamDownAfter')}
        min={10}
        max={3600}
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="health.flap_count"
        label={t('healthThresholds.flapCount')}
        unit={t('healthThresholds.flapCountUnit')}
        min={2}
        max={100}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="health.flap_window"
        label={t('healthThresholds.flapWindow')}
        min={60}
        max={3600}
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="health.lost_minutes_per_hour"
        label={t('healthThresholds.lostMinutes')}
        unit={t('healthThresholds.lostMinutesUnit')}
        min={1}
        max={59}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="health.merge_within"
        label={t('healthThresholds.mergeWithin')}
        min={0}
        max={3600}
      />
      {layer === 'global' && (
        <>
          <NumberSetting
            scope={scope}
            layer={layer}
            path="health.group_count"
            label={t('healthThresholds.groupCount')}
            unit={t('healthThresholds.groupCountUnit')}
            min={2}
            max={1000}
          />
          <DurationSetting
            scope={scope}
            layer={layer}
            path="health.group_window"
            label={t('healthThresholds.groupWindow')}
            min={10}
            max={600}
          />
        </>
      )}
    </SettingGroup>
  );
}

/**
 * `notifications.break_time`, kept in seconds and typed in seconds, minutes or hours: the global row
 * and a camera's own. Shared by the Notifications page and a camera's panel.
 */
export function BreakTimeSetting({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  return (
    <DurationSetting
      scope={scope}
      layer={layer}
      path="notifications.break_time"
      label="Break between pushes"
      info="After a push about a camera, the next push about the same camera waits this long, whatever set it off. The next one says how many were held; every event stays on the timeline and in search. Tamper, offline cameras and critical notices are never held. 0 turns the break off."
      min={0}
      max={3600}
    />
  );
}

/** For admins: the break between pushes about one camera, for every camera that sets none of its own. */
export function BreakTimeCard({ scope }: { scope: SettingsScope }) {
  const { isAdmin } = usePermissions();
  if (!isAdmin) return null;
  return (
    <SettingGroup title="Camera pushes">
      <BreakTimeSetting scope={scope} layer="global" />
    </SettingGroup>
  );
}

/**
 * My e-mail address, where e-mail notices go: a row of Preferences › Account › Notifications (an
 * administrator can also set it in Users). It saves itself when you leave the field or press Enter;
 * a refused address goes back to the one kept, marked.
 */
export function MyEmailRow() {
  const api = useApi();
  const { me } = usePermissions();
  const [kept, setKept] = useState<string | null>(me?.email ?? null);
  const [draft, setDraft] = useState(me?.email ?? '');
  const [refused, setRefused] = useState(false);

  const commit = async () => {
    const next = draft.trim() === '' ? null : draft.trim();
    if (next === kept) {
      setDraft(kept ?? '');
      return;
    }
    try {
      const stored = await api.putMyEmail(next);
      setKept(stored);
      setDraft(stored ?? '');
      setRefused(false);
    } catch {
      setDraft(kept ?? '');
      setRefused(true);
    }
  };

  return (
    <SettingRow label="E-mail address" labelFor="group">
      {(ids) => (
        <TextInput
          label="E-mail address"
          hideLabel
          type="email"
          autoComplete="email"
          placeholder="name@example.com"
          value={draft}
          invalid={refused}
          aria-describedby={ids.describedBy}
          onChange={(event) => {
            setDraft(event.target.value);
            setRefused(false);
          }}
          onBlur={() => {
            void commit();
          }}
          onKeyDown={(event) => {
            if (event.key === 'Enter') void commit();
          }}
        />
      )}
    </SettingRow>
  );
}

/**
 * Settings › Notifications: the server's own, an admin's. How notices reach one
 * person (their devices, e-mail address, channels, quiet hours, pause) is in Preferences; what
 * notifies them is on the Events page: a filter's Notify, and its Notifications tab.
 */
export function NotificationsSection({ scope }: { scope: SettingsScope }) {
  return (
    <div className={styles.stack}>
      <BreakTimeCard scope={scope} />
      <HealthThresholdsCard scope={scope} />
      <MailServerCard />
    </div>
  );
}
