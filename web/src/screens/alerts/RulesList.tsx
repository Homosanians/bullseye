import { Plus } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { AlertRule, ArmedState, RuleSummary, WeekSchedule } from '../../api/types';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { MenuButton } from '../../components/MenuButton';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { Switch } from '../../components/Switch';
import { ALL_WEEK, WeekScheduleField } from '../../components/WeekScheduleField';
import { navigate } from '../../navigation';
import { describeError } from '../errors';
import { ruleHref } from '../events/eventsAddress';
import { ARMED_INFO, ArmSwitch } from './ArmSwitch';
import { draftOf } from './ruleDraft';
import { PRIORITY_WORDS } from './ruleWords';
import styles from './alerts.module.css';

/** Where the built-in rule's kinds are chosen: the Alert column of Event types. */
export const EVENT_TYPES_HREF = '#/settings/events';

const BUILTIN_INFO =
  'Made by the box: the camera events ticked in the Alert column of Event types. It can be switched off, not deleted.';
const SCHEDULE_INFO =
  'Armed in the hours ticked, disarmed in the others. A switch by hand holds until the next change of the hours.';

/**
 * The Rules tab, an administrator's: Armed and its hours, then the alert rules in
 * their order, the built-in one among them. Each says its name, what it matches in words, its
 * priority, whether it pushes and its matches today, with its on/off switch and a "⋯" that edits,
 * moves it up or down (the order matters: the first push-on rule a person opted into is the one
 * that pushes) and deletes it. The built-in rule links to Event types and cannot be deleted.
 */
export function RulesList() {
  const api = useApi();
  const [rules, setRules] = useState<AlertRule[] | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [today, setToday] = useState<ReadonlyMap<string, RuleSummary>>(new Map());
  const [deleting, setDeleting] = useState<AlertRule | null>(null);

  const read = useCallback(() => {
    api.listAlertRules().then(
      (list) => {
        setRules(list);
        setFailure(null);
      },
      (failed: unknown) => {
        setFailure(describeError(failed).title);
      },
    );
  }, [api]);
  useEffect(read, [read]);

  const ids = rules?.map((rule) => rule.id).join(',') ?? '';
  useEffect(() => {
    let live = true;
    const list = ids === '' ? [] : ids.split(',');
    void Promise.all(
      list.map((id) =>
        api.getAlertRuleSummary(id).then(
          (summary) => [id, summary] as const,
          () => null,
        ),
      ),
    ).then((pairs) => {
      if (live) setToday(new Map(pairs.filter((pair) => pair !== null)));
    });
    return () => {
      live = false;
    };
  }, [api, ids]);

  const act = (asked: Promise<unknown>) => {
    asked.then(read, (failed: unknown) => {
      setFailure(describeError(failed).title);
      read();
    });
  };
  const move = (rule: AlertRule, by: -1 | 1) => {
    if (rules === null) return;
    const order = rules.map((one) => one.id);
    const at = order.indexOf(rule.id);
    const to = at + by;
    if (to < 0 || to >= order.length) return;
    order.splice(at, 1);
    order.splice(to, 0, rule.id);
    act(api.orderAlertRules(order));
  };

  return (
    <div className={styles.rulesList}>
      <ArmedGroup />
      <div className={styles.rulesHead}>
        <h2 className={styles.rulesTitle}>Alert rules</h2>
        <Button
          variant="primary"
          onClick={() => {
            navigate(ruleHref('new'));
          }}
        >
          <Icon icon={Plus} size="sm" /> New rule
        </Button>
      </div>
      {rules === null && failure === null && (
        <Status className={styles.alertsNote}>Loading the rules…</Status>
      )}
      {failure !== null && (
        <p role="alert" className={styles.alertsError}>
          {failure}
        </p>
      )}
      {rules !== null && (
        <ul className={styles.rulesRows} aria-label="Alert rules">
          {rules.map((rule, at) => (
            <RuleRow
              key={rule.id}
              rule={rule}
              summary={today.get(rule.id)}
              first={at === 0}
              last={at === rules.length - 1}
              onSwitch={(enabled) => {
                act(api.updateAlertRule(rule.id, { ...draftOf(rule), enabled }));
              }}
              onMove={(by) => {
                move(rule, by);
              }}
              onDelete={() => {
                setDeleting(rule);
              }}
            />
          ))}
        </ul>
      )}
      {deleting && (
        <ConfirmDialog
          title={`Delete ${deleting.name}?`}
          confirmLabel="Delete"
          destructive
          onCancel={() => {
            setDeleting(null);
          }}
          onConfirm={() => {
            const id = deleting.id;
            setDeleting(null);
            act(api.deleteAlertRule(id));
          }}
        >
          Its alerts stay in the feed.
        </ConfirmDialog>
      )}
    </div>
  );
}

function RuleRow({
  rule,
  summary,
  first,
  last,
  onSwitch,
  onMove,
  onDelete,
}: {
  rule: AlertRule;
  summary: RuleSummary | undefined;
  first: boolean;
  last: boolean;
  onSwitch: (enabled: boolean) => void;
  onMove: (by: -1 | 1) => void;
  onDelete: () => void;
}) {
  const builtin = rule.builtin !== null;
  const facts = [
    PRIORITY_WORDS[rule.priority],
    rule.push ? (rule.armedOnly ? 'Pushes while armed' : 'Pushes') : 'No push',
    summary === undefined ? null : `${summary.matchesToday.toLocaleString('en-US')} today`,
  ].filter((fact): fact is string => fact !== null);
  const options = [
    { value: 'edit', label: 'Edit' },
    ...(first ? [] : [{ value: 'up', label: 'Move up' }]),
    ...(last ? [] : [{ value: 'down', label: 'Move down' }]),
    ...(builtin ? [] : [{ value: 'delete', label: 'Delete' }]),
  ];
  return (
    <li className={styles.ruleRow} data-testid="rule-row" data-off={rule.enabled ? undefined : ''}>
      <Switch label={`${rule.name} on`} hideLabel checked={rule.enabled} onChange={onSwitch} />
      <span className={styles.ruleRowWords}>
        <a href={ruleHref(rule.id)} className={styles.ruleRowName}>
          {rule.name}
        </a>
        <span className={styles.ruleRowSummary} data-testid="rule-summary">
          {rule.summary}
        </span>
        <span className={styles.ruleRowFacts}>
          {facts.join(' · ')}
          {builtin && (
            <>
              {' · '}
              <a href={EVENT_TYPES_HREF}>Event types</a>
              <InfoTip about={rule.name}>{BUILTIN_INFO}</InfoTip>
            </>
          )}
        </span>
      </span>
      <MenuButton
        label={`More for ${rule.name}`}
        menuLabel={rule.name}
        options={options}
        onChoose={(value) => {
          if (value === 'edit') navigate(ruleHref(rule.id));
          else if (value === 'up') onMove(-1);
          else if (value === 'down') onMove(1);
          else onDelete();
        }}
      />
    </li>
  );
}

/** Armed now, and the hours it arms by itself (an administrator's). */
function ArmedGroup() {
  const api = useApi();
  const [state, setState] = useState<ArmedState | null>(null);
  const [hours, setHours] = useState<WeekSchedule | null>(null);
  const [saving, setSaving] = useState(false);
  useEffect(() => {
    let live = true;
    api.getArmed().then(
      (answer) => {
        if (live) setState(answer);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api]);
  const schedule = hours ?? state?.schedule ?? null;
  const changed = hours !== null && JSON.stringify(hours) !== JSON.stringify(state?.schedule);
  const put = (next: WeekSchedule | null) => {
    setSaving(true);
    api.putArmed({ schedule: next }).then(
      (answer) => {
        setState(answer);
        setHours(null);
        setSaving(false);
      },
      () => {
        setSaving(false);
      },
    );
  };
  return (
    <SettingGroup title="Armed">
      <SettingRow label="Armed" labelFor="group" info={ARMED_INFO}>
        <ArmSwitch bare />
      </SettingRow>
      {state !== null && (
        <SettingRow label="On a schedule" labelFor="group" info={SCHEDULE_INFO}>
          {(ids) => (
            <Switch
              label="On a schedule"
              hideLabel
              checked={schedule !== null}
              disabled={saving}
              describedBy={ids.describedBy}
              onChange={(on) => {
                if (on) setHours([...ALL_WEEK]);
                else {
                  setHours(null);
                  if (state.schedule !== null) put(null);
                }
              }}
            />
          )}
        </SettingRow>
      )}
      {schedule !== null && (
        <SettingRow label="Armed hours" labelFor="group" wide>
          {(ids) => (
            <WeekScheduleField value={schedule} describedBy={ids.describedBy} onChange={setHours} />
          )}
        </SettingRow>
      )}
      {changed && (
        <div className={styles.ruleActions}>
          <span className={styles.ruleActionsEnd}>
            <Button
              onClick={() => {
                setHours(null);
              }}
            >
              Cancel
            </Button>
            <Button
              variant="primary"
              disabled={saving}
              onClick={() => {
                put(hours);
              }}
            >
              Save hours
            </Button>
          </span>
        </div>
      )}
    </SettingGroup>
  );
}
