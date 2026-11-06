import { useEffect, useMemo, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  RULE_STAYS_MAX_SECONDS,
  RULE_STAYS_MIN_SECONDS,
  type AlertRule,
  type AlertRuleDraft,
  type Device,
  type RulePreview,
  type Zone,
} from '../../api/types';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { InfoTip } from '../../components/InfoTip';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { Switch } from '../../components/Switch';
import { TextInput } from '../../components/TextInput';
import { ALL_WEEK, WeekScheduleField } from '../../components/WeekScheduleField';
import { FilterFields } from '../../feed/FilterSheet';
import { navigate } from '../../navigation';
import { describeError } from '../errors';
import { parseNumber } from '../settings/fields';
import { useZoneClock } from '../useZoneClock';
import { RULES_HREF } from '../events/eventsAddress';
import { draftFromSeed, draftOf, filterOf, conditionsOf, newDraft, takeSeed } from './ruleDraft';
import { ruleWords } from './ruleWords';
import styles from './alerts.module.css';

/** Where a Stays rule starts. */
export const STAYS_START_SECONDS = 30;
/** How long the editor waits after a change before it asks for the preview again. */
export const PREVIEW_WAIT_MS = 500;

const TRIGGERS = [
  { value: 'enters', label: 'Enters' },
  { value: 'stays', label: 'Stays' },
] as const;
const SCHEDULES = [
  { value: 'always', label: 'Always' },
  { value: 'custom', label: 'Custom' },
] as const;
const PRIORITIES = [
  { value: 'normal', label: 'Normal' },
  { value: 'urgent', label: 'Urgent' },
] as const;

const TRIGGER_INFO =
  'Enters: once, when an object moves into the zones, or is first seen there moving; never for standing still. Stays: once per visit, when an object has been inside that long; with no zone, seen anywhere that long.';
const SCORE_INFO = "The detector's confidence an object must reach. Empty: any.";
const PRIORITY_INFO = 'Urgent alerts come first in the feed, and their pushes are marked urgent.';
const PUSH_INFO =
  'Sends a notice to whoever turned on this rule in their notifications. Every match goes in the feed either way.';
const COOLDOWN_INFO =
  "The least time between two pushes of this rule to one person, per camera. Empty: the camera's break between notices. 0: no wait.";
const ARMED_ONLY_INFO =
  'While disarmed, this rule sends nothing. Its matches still go in the feed.';
const AWAY_LABEL = 'Alert on the whole picture while away from home';
const AWAY_INFO =
  'While a PTZ camera looks away from its home view its zones do not fit the picture: this rule then matches anywhere in it.';
const STAYS_ROUGH_INFO =
  'The stored detections keep the zones an object entered, not how long it stayed: the count is of the objects that entered the zones, at most.';
const ESTIMATE_INFO = 'Too many detections to read in time: counted from a sample.';
const BUILTIN_INFO =
  "This rule's kinds are the camera events ticked in the Alert column of Event types: they are chosen there.";

type Errors = Record<string, string>;

/** The server's refusal, by field (`trigger.staysSeconds`), and its title for the rest. */
function errorsOf(failure: unknown): { fields: Errors; title: string } {
  const problem = describeError(failure);
  const fields: Errors = {};
  if (failure instanceof ApiError && 'errors' in problem && Array.isArray(problem.errors)) {
    for (const error of problem.errors as { path: string; message: string }[]) {
      fields[error.path] ??= error.message;
    }
  }
  return { fields, title: problem.title };
}

/** The editor's starting point: the rule read, a seed handed over by "Make this an alert rule", or a new rule. */
function useStart(ruleId: string): {
  rule: AlertRule | null;
  draft: AlertRuleDraft | null;
  failed: boolean;
} {
  const api = useApi();
  const [state, setState] = useState<{
    rule: AlertRule | null;
    draft: AlertRuleDraft | null;
    failed: boolean;
  }>(() => {
    if (ruleId !== 'new') return { rule: null, draft: null, failed: false };
    const seed = takeSeed();
    return { rule: null, draft: seed ? draftFromSeed(seed) : newDraft(), failed: false };
  });
  useEffect(() => {
    if (ruleId === 'new') return;
    let live = true;
    api.listAlertRules().then(
      (rules) => {
        const rule = rules.find((one) => one.id === ruleId) ?? null;
        if (live) setState({ rule, draft: rule ? draftOf(rule) : null, failed: rule === null });
      },
      () => {
        if (live) setState({ rule: null, draft: null, failed: true });
      },
    );
    return () => {
      live = false;
    };
  }, [api, ruleId]);
  return state;
}

/**
 * The rule editor, an administrator's: the name; the filter's sections (cameras,
 * zones, labels, sources, kinds, each "Only these" or "Leave out"); the trigger, Enters or Stays
 * N s; the hours; the least confidence; the priority; push, its cooldown and "only while armed";
 * on a PTZ camera, the whole picture while away from home. Before Save it says what the rule
 * would have matched in the last 24 h, and lists it. The built-in rule's conditions are Event
 * types' Alert column: only its name, priority and push are edited here.
 */
export function RuleEditor({ ruleId, cameras }: { ruleId: string; cameras: readonly Device[] }) {
  const api = useApi();
  const start = useStart(ruleId);
  const [draft, setDraft] = useState<AlertRuleDraft | null>(null);
  const shown = draft ?? start.draft;
  const [errors, setErrors] = useState<Errors>({});
  const [failure, setFailure] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [staysText, setStaysText] = useState<string | null>(null);
  const [scoreText, setScoreText] = useState<string | null>(null);
  const [cooldownText, setCooldownText] = useState<string | null>(null);

  if (start.failed) {
    return (
      <div className={styles.ruleEditor}>
        <p role="alert" className={styles.alertsNote}>
          The rule could not be loaded.
        </p>
        <Button
          onClick={() => {
            navigate(RULES_HREF);
          }}
        >
          Back to the rules
        </Button>
      </div>
    );
  }
  if (shown === null) {
    return (
      <div className={styles.ruleEditor}>
        <Status className={styles.alertsNote}>Loading the rule…</Status>
      </div>
    );
  }

  const builtin = shown.builtin === 'camera_events' || start.rule?.builtin === 'camera_events';
  const change = (next: Partial<AlertRuleDraft>) => {
    setDraft({ ...shown, ...next });
    // A changed field's refusal goes; the others stay until the next save.
    const keys = Object.keys(next);
    setErrors((was) =>
      Object.fromEntries(
        Object.entries(was).filter(([path]) => !keys.some((key) => path.startsWith(key))),
      ),
    );
  };
  const save = () => {
    setSaving(true);
    setFailure(null);
    const sent: AlertRuleDraft = { ...shown, name: shown.name.trim() };
    const asked =
      start.rule === null ? api.createAlertRule(sent) : api.updateAlertRule(start.rule.id, sent);
    asked.then(
      () => {
        navigate(RULES_HREF);
      },
      (refused: unknown) => {
        setSaving(false);
        const { fields, title } = errorsOf(refused);
        setErrors(fields);
        setFailure(Object.keys(fields).length > 0 ? null : title);
      },
    );
  };
  const stays = shown.trigger.kind === 'stays';

  return (
    <form
      className={styles.ruleEditor}
      aria-label={start.rule === null ? 'New alert rule' : `Edit ${start.rule.name}`}
      onSubmit={(event) => {
        event.preventDefault();
        save();
      }}
    >
      <SettingGroup title={start.rule === null ? 'New alert rule' : start.rule.name}>
        <SettingRow label="Name" error={errors.name}>
          {(ids) => (
            <TextInput
              id={ids.controlId}
              label="Name"
              hideLabel
              aria-labelledby={ids.labelId}
              aria-describedby={ids.describedBy}
              invalid={ids.invalid}
              value={shown.name}
              maxLength={60}
              autoComplete="off"
              onChange={(event) => {
                change({ name: event.target.value });
              }}
            />
          )}
        </SettingRow>
      </SettingGroup>
      {builtin ? (
        <SettingGroup title="Matches" info={BUILTIN_INFO}>
          <SettingRow label="Kinds">
            <a href="#/settings/events" className={styles.alertsLink}>
              Event types
            </a>
          </SettingRow>
        </SettingGroup>
      ) : (
        <SettingGroup title="Matches">
          <div className={styles.ruleFilter}>
            <FilterFields
              for="rule"
              filter={filterOf(shown.conditions)}
              onChange={(filter) => {
                change({ conditions: conditionsOf(filter) });
              }}
              cameras={cameras}
            />
          </div>
          {errors['conditions.zones.include[0]'] && (
            <p role="alert" className={styles.alertsError}>
              {errors['conditions.zones.include[0]']}
            </p>
          )}
        </SettingGroup>
      )}
      <SettingGroup title="When">
        {!builtin && (
          <SettingRow label="Trigger" labelFor="group" info={TRIGGER_INFO}>
            {(ids) => (
              <SegmentedControl
                label="Trigger"
                options={TRIGGERS}
                value={shown.trigger.kind}
                describedBy={ids.describedBy}
                onChange={(kind) => {
                  setStaysText(null);
                  change({
                    trigger:
                      kind === 'stays'
                        ? { kind, staysSeconds: STAYS_START_SECONDS }
                        : { kind, staysSeconds: null },
                  });
                }}
              />
            )}
          </SettingRow>
        )}
        {!builtin && stays && (
          <SettingRow label="For at least" error={errors['trigger.staysSeconds']}>
            {(ids) => (
              <NumberField
                id={ids.controlId}
                label="For at least"
                externalLabel
                unit="s"
                min={RULE_STAYS_MIN_SECONDS}
                max={RULE_STAYS_MAX_SECONDS}
                step={1}
                value={staysText ?? String(shown.trigger.staysSeconds ?? '')}
                invalid={ids.invalid}
                describedBy={ids.describedBy}
                onChange={(text) => {
                  setStaysText(text);
                  change({ trigger: { kind: 'stays', staysSeconds: parseNumber(text) } });
                }}
              />
            )}
          </SettingRow>
        )}
        {!builtin && (
          <SettingRow label="Hours" labelFor="group" error={errors.schedule}>
            {(ids) => (
              <SegmentedControl
                label="Hours"
                options={SCHEDULES}
                value={shown.schedule === null ? 'always' : 'custom'}
                describedBy={ids.describedBy}
                onChange={(choice) => {
                  change({ schedule: choice === 'always' ? null : [...ALL_WEEK] });
                }}
              />
            )}
          </SettingRow>
        )}
        {!builtin && shown.schedule !== null && (
          <SettingRow label="Hours of the week" labelFor="group" wide>
            {(ids) => (
              <WeekScheduleField
                value={shown.schedule ?? ALL_WEEK}
                describedBy={ids.describedBy}
                onChange={(schedule) => {
                  change({ schedule });
                }}
              />
            )}
          </SettingRow>
        )}
        {!builtin && (
          <SettingRow label="Least confidence" info={SCORE_INFO} error={errors.minScore}>
            {(ids) => (
              <NumberField
                id={ids.controlId}
                label="Least confidence"
                externalLabel
                unit="%"
                min={0}
                max={100}
                step={1}
                placeholder="Any"
                value={
                  scoreText ??
                  (shown.minScore === null ? '' : String(Math.round(shown.minScore * 100)))
                }
                invalid={ids.invalid}
                describedBy={ids.describedBy}
                onChange={(text) => {
                  setScoreText(text);
                  const percent = parseNumber(text);
                  change({ minScore: percent === null ? null : percent / 100 });
                }}
              />
            )}
          </SettingRow>
        )}
        <SettingRow label="Priority" labelFor="group" info={PRIORITY_INFO} error={errors.priority}>
          {(ids) => (
            <SegmentedControl
              label="Priority"
              options={PRIORITIES}
              value={shown.priority}
              describedBy={ids.describedBy}
              onChange={(priority) => {
                change({ priority });
              }}
            />
          )}
        </SettingRow>
      </SettingGroup>
      <SettingGroup title="Push">
        <SettingRow label="Push" labelFor="group" info={PUSH_INFO}>
          {(ids) => (
            <Switch
              label="Push"
              hideLabel
              checked={shown.push}
              describedBy={ids.describedBy}
              onChange={(push) => {
                change({ push });
              }}
            />
          )}
        </SettingRow>
        {shown.push && (
          <SettingRow
            label="Wait between pushes"
            info={COOLDOWN_INFO}
            error={errors.cooldownSeconds}
          >
            {(ids) => (
              <NumberField
                id={ids.controlId}
                label="Wait between pushes"
                externalLabel
                unit="s"
                min={0}
                step={1}
                placeholder="Camera"
                value={
                  cooldownText ??
                  (shown.cooldownSeconds === null ? '' : String(shown.cooldownSeconds))
                }
                invalid={ids.invalid}
                describedBy={ids.describedBy}
                onChange={(text) => {
                  setCooldownText(text);
                  change({ cooldownSeconds: parseNumber(text) });
                }}
              />
            )}
          </SettingRow>
        )}
        {shown.push && (
          <SettingRow label="Only while armed" labelFor="group" info={ARMED_ONLY_INFO}>
            {(ids) => (
              <Switch
                label="Only while armed"
                hideLabel
                checked={shown.armedOnly}
                describedBy={ids.describedBy}
                onChange={(armedOnly) => {
                  change({ armedOnly });
                }}
              />
            )}
          </SettingRow>
        )}
        {!builtin && (
          <AwayOption
            draft={shown}
            cameras={cameras}
            onChange={(ptzAwayWholeFrame) => {
              change({ ptzAwayWholeFrame });
            }}
          />
        )}
      </SettingGroup>
      <Preview draft={shown} cameras={cameras} />
      {failure !== null && (
        <p role="alert" className={styles.alertsError}>
          {failure}
        </p>
      )}
      <div className={styles.ruleActions}>
        {start.rule !== null && start.rule.builtin === null && (
          <Button
            variant="linkDanger"
            onClick={() => {
              setDeleting(true);
            }}
          >
            Delete
          </Button>
        )}
        <span className={styles.ruleActionsEnd}>
          <Button
            onClick={() => {
              navigate(RULES_HREF);
            }}
          >
            Cancel
          </Button>
          <Button variant="primary" type="submit" disabled={saving}>
            Save
          </Button>
        </span>
      </div>
      {deleting && start.rule !== null && (
        <ConfirmDialog
          title={`Delete ${start.rule.name}?`}
          confirmLabel="Delete"
          destructive
          onCancel={() => {
            setDeleting(false);
          }}
          onConfirm={() => {
            const id = start.rule?.id ?? '';
            setDeleting(false);
            api.deleteAlertRule(id).then(
              () => {
                navigate(RULES_HREF);
              },
              (refused: unknown) => {
                setFailure(describeError(refused).title);
              },
            );
          }}
        >
          Its alerts stay in the feed.
        </ConfirmDialog>
      )}
    </form>
  );
}

/** The cameras a draft names: its "Only these", or every camera less those left out. */
function chosenCameras(draft: AlertRuleDraft, cameras: readonly Device[]): Device[] {
  const { include, leaveOut } = draft.conditions.cameras;
  return cameras.filter((camera) =>
    include.length > 0 ? include.includes(camera.id) : !leaveOut.includes(camera.id),
  );
}

/** "Alert on the whole picture while away from home": only while a chosen camera has PTZ. */
function AwayOption({
  draft,
  cameras,
  onChange,
}: {
  draft: AlertRuleDraft;
  cameras: readonly Device[];
  onChange: (on: boolean) => void;
}) {
  const api = useApi();
  const chosen = chosenCameras(draft, cameras);
  const key = chosen.map((camera) => camera.id).join(',');
  const [ptz, setPtz] = useState<ReadonlySet<string>>(new Set());
  useEffect(() => {
    let live = true;
    const ids = key === '' ? [] : key.split(',');
    void Promise.all(
      ids.map((id) =>
        api.getPtzCapabilities(id).then(
          (caps) => (caps.hasPtz ? id : null),
          () => null,
        ),
      ),
    ).then((found) => {
      if (live) setPtz(new Set(found.filter((id): id is string => id !== null)));
    });
    return () => {
      live = false;
    };
  }, [api, key]);
  if (![...ptz].some((id) => chosen.some((camera) => camera.id === id))) return null;
  return (
    <SettingRow label={AWAY_LABEL} labelFor="group" info={AWAY_INFO}>
      {(ids) => (
        <Switch
          label={AWAY_LABEL}
          hideLabel
          checked={draft.ptzAwayWholeFrame}
          describedBy={ids.describedBy}
          onChange={onChange}
        />
      )}
    </SettingRow>
  );
}

/** The zones of the draft's cameras by id, for the draft's words. */
function useZoneNames(cameras: readonly Device[]): ReadonlyMap<string, string> {
  const api = useApi();
  const key = cameras.map((camera) => camera.id).join(',');
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  useEffect(() => {
    let live = true;
    const ids = key === '' ? [] : key.split(',');
    void Promise.all(ids.map((id) => api.getZones(id).catch(() => [] as Zone[]))).then((lists) => {
      if (live) setNames(new Map(lists.flat().map((zone) => [zone.id, zone.name])));
    });
    return () => {
      live = false;
    };
  }, [api, key]);
  return names;
}

/**
 * What the draft would have matched in the last 24 h, from the stored detections, asked again a
 * moment after each change: the count in words and the rows (at most 50), each its time, camera
 * and label. A Stays rule's count is of the objects that entered its zones (an (i) says so).
 */
function Preview({ draft, cameras }: { draft: AlertRuleDraft; cameras: readonly Device[] }) {
  const api = useApi();
  const clock = useZoneClock();
  const zoneNames = useZoneNames(cameras);
  const [answer, setAnswer] = useState<{ key: string; preview: RulePreview | null } | null>(null);
  // The name is no condition: a change of it asks nothing.
  const asked = useMemo(() => ({ ...draft, name: draft.name.trim() || 'Draft' }), [draft]);
  const key = JSON.stringify({ ...asked, name: '' });
  useEffect(() => {
    let live = true;
    const timer = setTimeout(() => {
      api.previewAlertRule(asked).then(
        (preview) => {
          if (live) setAnswer({ key, preview });
        },
        () => {
          if (live) setAnswer({ key, preview: null });
        },
      );
    }, PREVIEW_WAIT_MS);
    return () => {
      live = false;
      clearTimeout(timer);
    };
  }, [api, asked, key]);
  const names = new Map(cameras.map((camera) => [camera.id, camera.name]));
  const words = ruleWords(draft, (id) => zoneNames.get(id));
  const preview = answer?.key === key ? answer.preview : undefined;
  const count =
    preview === undefined || preview === null
      ? null
      : `${preview.estimated ? 'about ' : ''}${preview.count.toLocaleString('en-US')} ${
          preview.count === 1 ? 'time' : 'times'
        }`;
  return (
    <SettingGroup title="Preview">
      <p className={styles.ruleWords} data-testid="rule-words">
        {words}
      </p>
      <p className={styles.rulePreviewCount} role="status" data-testid="rule-preview">
        {preview === undefined
          ? 'Counting the last 24 h…'
          : preview === null
            ? 'The preview could not be made.'
            : `This rule would have matched ${count ?? ''} in the last 24 h`}
        {preview?.staysApproximate === true && (
          <InfoTip about="The count">{STAYS_ROUGH_INFO}</InfoTip>
        )}
        {preview?.estimated === true && !preview.staysApproximate && (
          <InfoTip about="The count">{ESTIMATE_INFO}</InfoTip>
        )}
      </p>
      {preview && preview.rows.length > 0 && (
        <ul className={styles.rulePreviewRows} aria-label="Matches of the last 24 h">
          {preview.rows.map((row) => (
            <li key={`${row.eventId}-${row.at}`} className={styles.rulePreviewRow}>
              <span className={styles.rulePreviewTime}>{clock.clock(Date.parse(row.at))}</span>
              <span>{names.get(row.cameraId) ?? row.cameraId}</span>
              <span className={styles.rulePreviewLabel}>{row.label}</span>
            </li>
          ))}
        </ul>
      )}
    </SettingGroup>
  );
}
