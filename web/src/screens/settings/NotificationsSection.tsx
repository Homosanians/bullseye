import { Bell, Mail } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import {
  NOTIFICATION_GROUPS,
  type CameraScopeModel,
  type NotificationRule,
  type NotificationRules,
  type NotificationTrigger,
  type PushDevice,
} from '../../api/types';
import { Button } from '../../components/Button';
import { InfoTip } from '../../components/InfoTip';
import { Icon } from '../../components/Icon';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import {
  deviceLabel,
  pushState,
  thisDeviceId,
  turnOffPush,
  turnOnPush,
  type PushState,
} from '../../push/pushSetup';
import { formatDateTime } from '../../time/boxTime';
import { describeError, type ErrorMessage } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { NumberSetting } from './fields';
import { MailServerCard } from './MailServerCard';
import styles from './notifications.module.css';
import { ScopeField } from './ScopeField';
import type { SettingsScope } from './useSettingsScope';

/** The words a state of push gets on the page (Q2): plain, and what to do about it. */
export const PUSH_STATE_WORDS: Readonly<Partial<Record<PushState, string>>> = {
  insecure:
    "This browser does not trust the server's address, so it cannot receive push. Open Bullseye by an address with a trusted certificate (see the docs: Push notifications). A private or incognito window cannot receive push either.",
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

  useEffect(() => {
    let current = true;
    void pushState().then((next) => {
      if (current) setState(next);
    });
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
        await api.removePushDevice(device.id);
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
    });

  const words = state === null ? undefined : PUSH_STATE_WORDS[state];
  return (
    <>
      <SettingGroup title="This device">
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

// ---------- What to notify ----------

const RULE_LABEL: Readonly<Record<NotificationTrigger, string>> = {
  camera_offline: 'Camera goes offline',
  camera_online: 'Camera comes back',
  recorder_unreachable: 'Recorder not answering',
  storage_problem: 'Storage needs attention',
  'onvif_profile_t.motion': 'Motion',
  'onvif_profile_t.tamper': 'Tampering',
  'onvif_profile_t.audio_alarm': 'Audio alarm',
  'onvif_profile_t.io_input': 'Input triggered',
  'onvif_profile_m.person': 'Person',
  'onvif_profile_m.vehicle': 'Vehicle',
  'onvif_profile_m.face': 'Face',
  'onvif_profile_m.plate': 'Licence plate',
  'onvif_profile_m.line_cross': 'Line crossing',
  'onvif_profile_m.intrusion': 'Intrusion',
};

const RULE_TIP: Readonly<Record<NotificationTrigger, string>> = {
  camera_offline: 'A camera has sent nothing for longer than the offline time.',
  camera_online: 'A camera that was offline sends again.',
  recorder_unreachable: 'The part of Bullseye that records stops answering.',
  storage_problem: 'The disk is nearly full, cannot be written to, or footage is being lost.',
  'onvif_profile_t.motion': 'The camera says it sees movement. Many cameras say it all day.',
  'onvif_profile_t.tamper': 'The camera says it was covered, moved or blinded.',
  'onvif_profile_t.audio_alarm': 'The camera hears a loud sound.',
  'onvif_profile_t.io_input': 'An input on the camera, such as a door contact, changes.',
  'onvif_profile_m.person': 'The camera says it sees a person.',
  'onvif_profile_m.vehicle': 'The camera says it sees a vehicle.',
  'onvif_profile_m.face': 'The camera says it sees a face.',
  'onvif_profile_m.plate': 'The camera says it reads a number plate.',
  'onvif_profile_m.line_cross': 'Something crosses a line drawn on the camera.',
  'onvif_profile_m.intrusion': 'Something enters an area drawn on the camera.',
};

/** Each source is a group of its own: camera motion and camera detections are never one list. */
const GROUP_TITLE: Readonly<Record<(typeof NOTIFICATION_GROUPS)[number], string>> = {
  cameras: 'Cameras',
  system: 'System',
  onvif_profile_t: 'Camera alarms',
  onvif_profile_m: 'Camera analytics',
};

/** The small line under the heading of a camera-event group: where its events come from. */
const GROUP_NOTE: Readonly<Partial<Record<(typeof NOTIFICATION_GROUPS)[number], string>>> = {
  onvif_profile_t: "From the camera's basic alarms",
  onvif_profile_m: "From the camera's own analytics",
};

/** Said under a row that is off until it is turned on, and why. */
const RULE_NOTE: Readonly<Partial<Record<NotificationTrigger, string>>> = {
  'onvif_profile_t.motion': 'Off by default: motion is frequent.',
};

/** Rows only an admin sees: the other system rows (the recorder) are for everyone. */
const ADMIN_ONLY_RULES: readonly NotificationTrigger[] = ['storage_problem'];

const GROUP_ORDER = ['cameras', 'system', 'onvif_profile_t', 'onvif_profile_m'] as const;

interface RuleToggleProps {
  rule: NotificationRule;
  channel: 'push' | 'email';
  onChange: (on: boolean) => void;
}

function RuleToggle({ rule, channel, onChange }: RuleToggleProps) {
  const label = RULE_LABEL[rule.trigger];
  const on = rule[channel];
  const available = channel === 'push' ? rule.pushAvailable : rule.emailAvailable;
  const name = channel === 'push' ? 'Push' : 'E-mail';
  return (
    <button
      type="button"
      className={styles.toggle}
      aria-pressed={on}
      aria-label={`${name} for ${label}`}
      disabled={!available}
      onClick={() => {
        onChange(!on);
      }}
    >
      <Icon icon={channel === 'push' ? Bell : Mail} />
    </button>
  );
}

const sameRules = (a: readonly NotificationRule[], b: readonly NotificationRule[]) =>
  a.length === b.length &&
  a.every((rule, at) => rule.push === b[at]?.push && rule.email === b[at].email);

const sameScope = (a: CameraScopeModel, b: CameraScopeModel) =>
  a.kind === b.kind &&
  a.cameras.length === b.cameras.length &&
  a.cameras.every((id) => b.cameras.includes(id));

/**
 * "What to notify": a row for each kind of event, by source, with a bell for push and an envelope
 * for e-mail, and the cameras they are about. A channel that cannot work now is greyed and its
 * (i) says why. System rows are for administrators.
 */
export function NotificationMatrixCard() {
  const api = useApi();
  const { isAdmin } = usePermissions();
  const [saved, setSaved] = useState<NotificationRules | null>(null);
  const [rules, setRules] = useState<NotificationRule[]>([]);
  const [cameras, setCameras] = useState<CameraScopeModel>({ kind: 'allExcept', cameras: [] });
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    api.getNotificationRules().then(
      (answer) => {
        if (!current) return;
        setSaved(answer);
        setRules(answer.rules);
        setCameras(answer.cameras);
      },
      (failure: unknown) => {
        if (current) setError(messageOf(failure));
      },
    );
    api.listDevices().then(
      (list) => {
        if (current) setNames(new Map(list.map((device) => [device.id, device.name])));
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);

  const shown = useMemo(
    () => rules.filter((rule) => isAdmin || !ADMIN_ONLY_RULES.includes(rule.trigger)),
    [rules, isAdmin],
  );
  const dirty =
    saved !== null && (!sameRules(saved.rules, rules) || !sameScope(saved.cameras, cameras));

  function change(trigger: NotificationTrigger, channel: 'push' | 'email', on: boolean) {
    setDone(null);
    setRules((list) =>
      list.map((rule) => (rule.trigger === trigger ? { ...rule, [channel]: on } : rule)),
    );
  }

  async function save() {
    setBusy(true);
    setError(null);
    setDone(null);
    try {
      const answer = await api.putNotificationRules(
        shown.map(({ trigger, push, email }) => ({ trigger, push, email })),
        cameras,
      );
      setSaved(answer);
      setRules(answer.rules);
      setCameras(answer.cameras);
      setDone('Saved.');
    } catch (failure) {
      setError(messageOf(failure));
    } finally {
      setBusy(false);
    }
  }

  return (
    <SettingGroup
      title="What to notify"
      description="Choose how each kind of event reaches you: the bell is push, the envelope is e-mail."
    >
      {saved === null && error === null && <p className={styles.empty}>Loading…</p>}
      {GROUP_ORDER.map((group) => {
        const inGroup = shown.filter((rule) => rule.group === group);
        if (inGroup.length === 0) return null;
        const titleId = `notify-group-${group}`;
        return (
          <section key={group} aria-labelledby={titleId} className={styles.matrixGroup}>
            <div className={styles.matrixHead}>
              <div className={styles.matrixHeading}>
                <h4 id={titleId} className={styles.matrixTitle}>
                  {GROUP_TITLE[group]}
                </h4>
                {GROUP_NOTE[group] !== undefined && (
                  <p className={styles.matrixNote}>{GROUP_NOTE[group]}</p>
                )}
              </div>
              <div className={styles.channels} aria-hidden="true">
                <span>Push</span>
                <span>E-mail</span>
              </div>
            </div>
            <ul className={styles.rows}>
              {inGroup.map((rule) => {
                const label = RULE_LABEL[rule.trigger];
                const unavailable = !rule.pushAvailable || !rule.emailAvailable;
                return (
                  <li key={rule.trigger} className={styles.rule}>
                    <span className={styles.ruleText}>
                      <span className={styles.ruleLabel}>
                        {label}
                        <InfoTip about={label} align="start">
                          {RULE_TIP[rule.trigger]}
                          {unavailable && rule.unavailableReason !== null
                            ? ` ${rule.unavailableReason}`
                            : ''}
                        </InfoTip>
                      </span>
                      {RULE_NOTE[rule.trigger] !== undefined && (
                        <span className={styles.ruleNote}>{RULE_NOTE[rule.trigger]}</span>
                      )}
                    </span>
                    <span className={styles.toggles}>
                      <RuleToggle
                        rule={rule}
                        channel="push"
                        onChange={(on) => {
                          change(rule.trigger, 'push', on);
                        }}
                      />
                      <RuleToggle
                        rule={rule}
                        channel="email"
                        onChange={(on) => {
                          change(rule.trigger, 'email', on);
                        }}
                      />
                    </span>
                  </li>
                );
              })}
            </ul>
          </section>
        );
      })}
      {saved !== null && (
        <>
          <div className={styles.cameras}>
            <ScopeField
              label="For cameras"
              value={cameras}
              cameras={names}
              emptyOnlyNote="With no camera chosen, no camera sends you a notice."
              onChange={(next) => {
                setDone(null);
                setCameras(next);
              }}
            />
          </div>
          <SettingNote>
            Only cameras you may watch can send you notices, whatever is chosen here.
          </SettingNote>
          <div className={styles.saveRow}>
            <Button variant="primary" disabled={busy || !dirty} onClick={() => void save()}>
              Save
            </Button>
          </div>
        </>
      )}
      <Status>{done}</Status>
      <ErrorAlert>{error}</ErrorAlert>
    </SettingGroup>
  );
}

/** For admins: how long a camera may send nothing before it counts as offline. */
export function OfflineAfterCard({ scope }: { scope: SettingsScope }) {
  const { isAdmin } = usePermissions();
  if (!isAdmin) return null;
  return (
    <SettingGroup title="Offline cameras">
      <NumberSetting
        scope={scope}
        layer="global"
        path="events.offline_after"
        label="Camera counts as offline after"
        info="How long a camera sends nothing before it counts as offline, and the offline notice goes out."
        unit="s"
        min={10}
        max={3600}
      />
    </SettingGroup>
  );
}

/** The Notifications page. */
export function NotificationsSection({ scope }: { scope: SettingsScope }) {
  const { isAdmin } = usePermissions();
  return (
    <div className={styles.stack}>
      <PushDevicesCard />
      <NotificationMatrixCard />
      {isAdmin && <OfflineAfterCard scope={scope} />}
      {isAdmin && <MailServerCard />}
    </div>
  );
}
