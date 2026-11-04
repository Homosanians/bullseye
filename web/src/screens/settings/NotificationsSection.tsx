import { Bell, Mail } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import {
  type CameraScopeModel,
  type NotificationRule,
  type NotificationRules,
  type NotificationTrigger,
  type PushDevice,
  isAlertRuleTrigger,
} from '../../api/types';
import { Button, useConfirmation } from '../../components/Button';
import { cx } from '../../components/cx';
import { areaHref } from '../areas';
import { InfoTip } from '../../components/InfoTip';
import { Icon } from '../../components/Icon';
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
import {
  detectionGroupWords,
  SERVER_GROUP,
  compareKinds,
  groupWords,
  kindLabel,
} from '../../events/eventWords';
import { formatDateTime } from '../../time/boxTime';
import { describeError, type ErrorMessage } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { DurationSetting, type Layer } from './fields';
import { MailServerCard } from './MailServerCard';
import styles from './notifications.module.css';
import { ScopeField } from './ScopeField';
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

// ---------- What to notify ----------

/**
 * A row's words: a camera kind as Search and the timeline say it (`eventWords`), and the
 * server's own events in the words of what happens.
 */
const SERVER_RULE_LABEL: Readonly<Record<string, string>> = {
  camera_offline: 'Camera offline',
  camera_online: 'Camera back online',
  recorder_unreachable: kindLabel('recorder_unreachable'),
  bullseye_offline: kindLabel('bullseye_offline'),
  storage_problem: kindLabel('storage_problem'),
};

/** The kind a trigger is about: `onvif_profile_t.motion` is `motion`; a server trigger is its own. */
const triggerKind = (trigger: NotificationTrigger) => ({
  kind: trigger.includes('.') ? trigger.slice(trigger.indexOf('.') + 1) : trigger,
});

/** A row's words; an alert rule's row is the rule's name. */
function ruleLabel(rule: Pick<NotificationRule, 'trigger' | 'name'>): string {
  const { trigger } = rule;
  if (isAlertRuleTrigger(trigger)) return rule.name ?? 'Alert rule';
  const dot = trigger.indexOf('.');
  return dot < 0
    ? (SERVER_RULE_LABEL[trigger] ?? kindLabel(trigger))
    : kindLabel(trigger.slice(dot + 1));
}

/** The (i) of an alert rule's row: what makes it push. */
const ALERT_RULE_TIP = 'Bullseye pushes when a detection matches this alert rule.';

/** The built-in rule the camera's own rows belong to: its kinds are ticked Alert. */
export const CAMERA_EVENTS_RULE = 'Camera events ticked Alert';

const RULE_TIP: Readonly<Partial<Record<NotificationTrigger, string>>> = {
  camera_offline: 'A camera has sent nothing for longer than the offline time.',
  camera_online: 'A camera that was offline sends again.',
  recorder_unreachable: 'The part of Bullseye that records stops answering.',
  bullseye_offline: 'Bullseye stopped, was updated, lost power or was stopped unexpectedly.',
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

/**
 * The sections of the matrix: Alert rules (a row per rule, by its name, in the rules' order;
 * a project decision), then the camera's own rows, which the built-in rule "Camera events ticked Alert"
 * pushes by kind: Camera alarms and Camera analytics (one source each, never merged, every row
 * one alarm type of that source), and Server (cameras going offline, the recorder, the storage).
 * Bullseye's detector rows (`server_analytics.<label>`) are not shown: the alert rules made from
 * them push now, and they are kept, unchanged, for the alerts made before. A camera's status
 * reports are never offered: they are not alarms.
 */
const SECTIONS: readonly {
  id: string;
  title: string;
  groups: readonly string[];
  note?: string;
}[] = [
  { id: 'alert_rules', title: 'Alert rules', groups: ['alert_rules'] },
  {
    id: 'onvif_profile_t',
    title: detectionGroupWords('onvif_profile_t'),
    groups: ['onvif_profile_t'],
    note: CAMERA_EVENTS_RULE,
  },
  {
    id: 'onvif_profile_m',
    title: detectionGroupWords('onvif_profile_m'),
    groups: ['onvif_profile_m'],
    note: CAMERA_EVENTS_RULE,
  },
  { id: SERVER_GROUP, title: groupWords(SERVER_GROUP), groups: ['cameras', 'system'] },
];

/** Said under a row that is off until it is turned on, and why. */
const RULE_NOTE: Readonly<Partial<Record<NotificationTrigger, string>>> = {
  'onvif_profile_t.motion': 'Off by default: motion is frequent.',
};

/**
 * Said under a camera-event row that cannot notify, and how to change it: a type that is not
 * detected makes no event, and only an Alert notifies (`events.counted`). The place is a link to
 * the type's row in Settings › Events for those who may open it.
 */
export const SILENT_ROW_PLACE = 'Events › Event types';

/**
 * The words before the place, or null when every camera the user may see can notify of the row's
 * type. Off on all of them: "Not detected" or "Not an alert"; on some: how many of how many.
 */
export function silentLead(rule: NotificationRule): string | null {
  if (rule.recordedOff) return 'Not detected: turn on in';
  if (rule.alertOff) return 'Not an alert: turn on Alert in';
  const { cameras, recordedOffCameras: notDetected, alertOffCameras: notAlert } = rule;
  const of = `of ${cameras.toString()} cameras`;
  if (notDetected > 0 && notAlert > 0)
    return `Not detected on ${notDetected.toString()} and not an alert on ${notAlert.toString()} ${of}: turn on in`;
  if (notDetected > 0) return `Not detected on ${notDetected.toString()} ${of}: turn on in`;
  if (notAlert > 0) return `Not an alert on ${notAlert.toString()} ${of}: turn on Alert in`;
  return null;
}

/**
 * True when no camera the user may see can notify of the row's type: its channels read as
 * inactive. A row that still notifies from some cameras keeps them as they are.
 */
const silentOnAll = (rule: NotificationRule) =>
  rule.recordedOff ||
  rule.alertOff ||
  (rule.cameras > 0 && rule.recordedOffCameras + rule.alertOffCameras === rule.cameras);

/** The Event types row a silent row's link goes to: the type's own row of the tree. */
const eventTypePath = (trigger: NotificationTrigger) => `events.record.${trigger}`;

const noteId = (trigger: NotificationTrigger) =>
  `notify-note-${trigger.replace(/[^A-Za-z0-9_-]/g, '-')}`;

/** Rows only an admin sees: the other system rows (the recorder) are for everyone. */
const ADMIN_ONLY_RULES: readonly NotificationTrigger[] = ['storage_problem'];

interface RuleToggleProps {
  rule: NotificationRule;
  channel: 'push' | 'email';
  onChange: (on: boolean) => void;
}

function RuleToggle({ rule, channel, onChange }: RuleToggleProps) {
  const label = ruleLabel(rule);
  const on = rule[channel];
  const available = channel === 'push' ? rule.pushAvailable : rule.emailAvailable;
  const name = channel === 'push' ? 'Push' : 'E-mail';
  // A row that cannot notify keeps its choice for later: usable, but muted and said why.
  return (
    <button
      type="button"
      className={cx(styles.toggle, silentOnAll(rule) && styles.toggleSilent)}
      aria-pressed={on}
      aria-label={`${name} for ${label}`}
      aria-describedby={silentLead(rule) !== null ? noteId(rule.trigger) : undefined}
      disabled={!available}
      onClick={() => {
        onChange(!on);
      }}
    >
      <Icon icon={channel === 'push' ? Bell : Mail} />
    </button>
  );
}

/**
 * The one short line under a row that cannot notify: why, and where to change it. `onOpen`, for
 * those who may open Recording, makes the place a link that lands on the type's row.
 */
function SilentNote({ rule, onOpen }: { rule: NotificationRule; onOpen?: () => void }) {
  const lead = silentLead(rule);
  if (lead === null) return null;
  return (
    <span id={noteId(rule.trigger)} className={styles.ruleNote}>
      {lead}{' '}
      {onOpen ? (
        <a href={`${areaHref('settings')}/events`} className={styles.ruleLink} onClick={onOpen}>
          {SILENT_ROW_PLACE}
        </a>
      ) : (
        SILENT_ROW_PLACE
      )}
    </span>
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
 * (i) says why. A camera-event row that cannot notify (not detected, or not an Alert) says so
 * under its label, with its channels muted but kept. System rows are for administrators. `scope`
 * is the global settings scope, through which the note's link focuses the type in Recording.
 */
export function NotificationMatrixCard({ scope }: { scope?: SettingsScope }) {
  const api = useApi();
  const { isAdmin } = usePermissions();
  const [saved, setSaved] = useState<NotificationRules | null>(null);
  const [rules, setRules] = useState<NotificationRule[]>([]);
  const [cameras, setCameras] = useState<CameraScopeModel>({ kind: 'allExcept', cameras: [] });
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // Said only: the Save button shows the confirmation (design-system/patterns/feedback.md).
  const [done, setDone] = useState<string | null>(null);
  const saving = useConfirmation();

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
    // The detector's own rows are not shown nor sent: the box keeps them as they are.
    () =>
      rules.filter(
        (rule) =>
          rule.group !== 'server_analytics' &&
          (isAdmin || !ADMIN_ONLY_RULES.includes(rule.trigger)),
      ),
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
      saving.confirm('Saved');
    } catch (failure) {
      setError(messageOf(failure));
    } finally {
      setBusy(false);
    }
  }

  return (
    <SettingGroup
      title="What to notify"
      info="Choose how each kind of event reaches you: the bell is push, the envelope is e-mail."
      footer={
        saved === null ? undefined : (
          <Button
            variant="primary"
            disabled={busy || !dirty}
            confirmed={dirty ? null : saving.confirmed}
            onClick={() => void save()}
          >
            Save
          </Button>
        )
      }
    >
      {saved === null && error === null && <p className={styles.empty}>Loading…</p>}
      {SECTIONS.map((section) => {
        // In the one kind order of Search, the timeline legend and Logs; alert rules in their own order.
        const inGroup = section.groups.flatMap((group) =>
          shown.filter((rule) => rule.group === group),
        );
        if (section.id !== 'alert_rules')
          inGroup.sort((a, b) => compareKinds(triggerKind(a.trigger), triggerKind(b.trigger)));
        if (inGroup.length === 0) return null;
        const titleId = `notify-group-${section.id}`;
        return (
          <section key={section.id} aria-labelledby={titleId} className={styles.matrixGroup}>
            <div className={styles.matrixHead}>
              <div className={styles.matrixHeading}>
                <h4 id={titleId} className={styles.matrixTitle}>
                  {section.title}
                </h4>
                {section.note !== undefined && (
                  <span className={styles.matrixNote}>{section.note}</span>
                )}
              </div>
              <div className={styles.channels} aria-hidden="true">
                <span>Push</span>
                <span>E-mail</span>
              </div>
            </div>
            <ul className={styles.rows}>
              {inGroup.map((rule) => {
                const label = ruleLabel(rule);
                const unavailable = !rule.pushAvailable || !rule.emailAvailable;
                return (
                  <li key={rule.trigger} className={styles.rule}>
                    <span className={styles.ruleText}>
                      <span className={styles.ruleLabel}>
                        {label}
                        <InfoTip about={label} align="start">
                          {isAlertRuleTrigger(rule.trigger)
                            ? ALERT_RULE_TIP
                            : (RULE_TIP[rule.trigger] ?? '')}
                          {unavailable && rule.unavailableReason !== null
                            ? ` ${rule.unavailableReason}`
                            : ''}
                        </InfoTip>
                      </span>
                      {silentLead(rule) !== null ? (
                        <SilentNote
                          rule={rule}
                          onOpen={
                            isAdmin && scope !== undefined
                              ? () => {
                                  scope.requestFocus(eventTypePath(rule.trigger));
                                }
                              : undefined
                          }
                        />
                      ) : (
                        RULE_NOTE[rule.trigger] !== undefined && (
                          <span className={styles.ruleNote}>{RULE_NOTE[rule.trigger]}</span>
                        )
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
              info="Only cameras you may watch can send you notices, whatever is chosen here."
              onChange={(next) => {
                setDone(null);
                setCameras(next);
              }}
            />
          </div>
        </>
      )}
      <Status className="sr-only">{done}</Status>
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

/** The Notifications page. */
export function NotificationsSection({ scope }: { scope: SettingsScope }) {
  const { isAdmin } = usePermissions();
  return (
    <div className={styles.stack}>
      <PushDevicesCard />
      <NotificationMatrixCard scope={scope} />
      {isAdmin && <BreakTimeCard scope={scope} />}
      {isAdmin && <OfflineAfterCard scope={scope} />}
      {isAdmin && <MailServerCard />}
    </div>
  );
}
