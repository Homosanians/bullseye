import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { PushDevice } from '../../api/types';
import { Button } from '../../components/Button';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Callout } from '../../components/Callout';
import { Status } from '../../components/Status';
import {
  deviceLabel,
  pushState,
  removeDevice,
  thisDeviceId,
  turnOffPush,
  turnOnPush,
  type PushState,
} from '../../push/pushSetup';
import { formatDateTime } from '../../time/boxTime';
import { describeError, type ErrorMessage } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { DurationSetting, type Layer } from './fields';
import { MailServerCard } from './MailServerCard';
import styles from './notifications.module.css';
import type { SettingsScope } from './useSettingsScope';

/** The words a state of push gets on the page (Q2): plain, and what to do about it. */
export const PUSH_STATE_WORDS: Readonly<Partial<Record<PushState, string>>> = {
  insecure:
    "This browser does not trust the server's address, so it cannot receive push. Open Bullseye by an address with a trusted certificate: on a phone, install the server's certificate from Settings › Network first (see the docs: Push notifications). A private or incognito window cannot receive push either.",
  iosNeedsInstall:
    'On iPhone and iPad, add Bullseye to the Home Screen (Share, then Add to Home Screen) and open it from there.',
  blocked: "Notifications are blocked for this site in the browser's settings.",
  failed: 'Bullseye could not set up push in this browser just now. Try again in a moment.',
  unsupported: 'This browser cannot receive push. E-mail still works.',
};

const messageOf = (error: unknown): string => {
  const { title, detail }: ErrorMessage = describeError(error);
  return detail ? `${title}. ${detail}` : title;
};

/**
 * "This device" and "Your devices": whether this browser gets push, the way to turn it on or off
 * and test it, and every device the person has made.
 */
export function PushDevicesCard() {
  const api = useApi();
  const [state, setState] = useState<PushState | null>(null);
  const [devices, setDevices] = useState<PushDevice[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<string | null>(null);
  const [contactSet, setContactSet] = useState(true);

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
      setResult('Push is on for this device.');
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
      setResult(`${device.label} was removed.`);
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

  const words = state === null ? undefined : PUSH_STATE_WORDS[state];
  return (
    <>
      <SettingGroup title="This device">
        {!contactSet && (
          <Callout tone="warning">
            iPhones, iPads and Macs get no push until an admin has an e-mail address.
          </Callout>
        )}
        <SettingRow label="Push on this device" labelFor="group">
          <div className={styles.body} style={{ padding: 0 }}>
            {state === null && <p className={styles.words}>Checking this browser…</p>}
            {words !== undefined && <p className={styles.words}>{words}</p>}
            {state === 'failed' && (
              <div className={styles.actions}>
                <Button
                  variant="link"
                  className={styles.action}
                  onClick={() => {
                    setState(null);
                    void pushState().then(setState);
                  }}
                >
                  Try again
                </Button>
              </div>
            )}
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
      <SettingGroup title="Your devices">
        {devices !== null && devices.length === 0 && (
          <p className={styles.empty}>No device gets push yet.</p>
        )}
        {devices !== null && devices.length > 0 && (
          <ul className={styles.devices}>
            {devices.map((device) => (
              <li key={device.id} className={styles.device}>
                <div className={styles.deviceText}>
                  <span className={styles.deviceName}>
                    {device.label}
                    {device.id === thisDeviceId() ? ' (this device)' : ''}
                  </span>
                  <span className={styles.deviceFacts}>
                    Added {formatDateTime(device.createdAt)}
                    {' · '}
                    {device.lastDeliveredAt === null
                      ? 'Nothing sent yet'
                      : `Last sent ${formatDateTime(device.lastDeliveredAt)}`}
                    {device.failing ? ' · Not getting through' : ''}
                  </span>
                </div>
                <Button
                  variant="linkDanger"
                  className={styles.action}
                  disabled={busy}
                  aria-label={`Remove ${device.label}`}
                  onClick={() => {
                    void turnOff(device);
                  }}
                >
                  Remove
                </Button>
              </li>
            ))}
          </ul>
        )}
      </SettingGroup>
    </>
  );
}

/** For admins: how long a camera may send nothing before it counts as offline. */
export function OfflineAfterCard({ scope }: { scope: SettingsScope }) {
  const { isAdmin } = usePermissions();
  if (!isAdmin) return null;
  return (
    <SettingGroup title="Offline cameras">
      <DurationSetting
        scope={scope}
        layer="global"
        path="events.offline_after"
        label="Camera counts as offline after"
        info="How long a camera sends nothing before it counts as offline, and the offline notice goes out."
        min={10}
        max={3600}
      />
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
      info="After a push about a camera, the next push about the same camera waits this long, whatever set it off. The next one says how many were held; every event stays on the timeline and in search. Tamper and offline cameras are never held. 0 turns the break off."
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
 * My e-mail address, where e-mail notices go: the user's own, set with their account (no route
 * lets a user change it yet; an administrator does, in Users).
 */
export function MyEmailCard() {
  const { me } = usePermissions();
  return (
    <SettingGroup title="My e-mail address">
      <p className={styles.subscriptionNote}>
        {me?.email ??
          'None yet: e-mail notices cannot reach you. An administrator sets it in Users.'}
      </p>
    </SettingGroup>
  );
}

/**
 * Settings › Notifications: only how notices reach me (my devices,
 * my e-mail address) and, for an administrator, the box's pushes and mail server. What notifies me
 * is on the Events page: a filter's Notify, and its Notifications tab.
 */
export function NotificationsSection({ scope }: { scope: SettingsScope }) {
  const { isAdmin } = usePermissions();
  return (
    <div className={styles.stack}>
      <PushDevicesCard />
      <MyEmailCard />
      <p className={styles.subscriptionNote}>
        What notifies you is chosen on the Events page: a filter&apos;s Notify, and{' '}
        <a href="#/events/notifications">its Notifications tab</a>.
      </p>
      {isAdmin && <BreakTimeCard scope={scope} />}
      {isAdmin && <OfflineAfterCard scope={scope} />}
      {isAdmin && <MailServerCard />}
    </div>
  );
}
