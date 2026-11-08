import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { FilterRule, FilterRuleKind, RulePriority, SavedFilter } from '../api/types';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { useSaveFailures } from '../components/saveFailure';
import { Switch } from '../components/Switch';
import { SWITCH_OVER_DETAIL, SWITCH_OVER_WORDS, isFilterInUse, refusalWords } from './problems';

const PRIORITY_INFO =
  'Urgent comes first in the feed, and is where subscriptions start their level. Normal is no rule.';
const KEEP_INFO = "Footage of what this filter matches is kept longer (the event's own retention).";
const RULES_INFO = 'For everyone who reads this filter. Each change is saved at once and audited.';
/** The rules on, or off for everyone for a while (a choice saved at once). */
const OFF_FOR = [
  { value: 'on', label: 'On' },
  { value: '1', label: 'Off for 1 hour' },
  { value: '24', label: 'Off for 24 hours' },
  { value: '168', label: 'Off for 7 days' },
  { value: 'off', label: 'Off until turned on again' },
];

/** "Off for everyone until 6 Nov 2026, 18:00", "Off for everyone", or null while the rules act. */
export function rulesOffWords(rules: readonly FilterRule[], now = Date.now()): string | null {
  if (rules.length === 0 || rules.some((rule) => rule.on)) return null;
  const until = rules
    .map((rule) => (rule.offUntil === null ? null : Date.parse(rule.offUntil)))
    .filter((at): at is number => at !== null && at > now);
  if (until.length === 0) return 'Off for everyone';
  return `Off for everyone until ${new Date(Math.min(...until)).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })}`;
}

/**
 * The administrator's rules of a public filter (R5), a card under
 * Then: Priority, one Normal | Urgent choice (normal is no rule); Keep footage, one switch; and
 * whether they act, or are off for everyone for a while. Each saves at once (audited, for
 * everyone): a refusal marks its control (README rule 23).
 */
export function FilterRules({ filter }: { filter: SavedFilter }) {
  const api = useApi();
  const [rules, setRules] = useState<readonly FilterRule[] | null>(null);
  const [inUse, setInUse] = useState(false);
  const [busy, setBusy] = useState(false);
  const refusals = useSaveFailures();

  useEffect(() => {
    let live = true;
    api.listFilterRules(filter.id).then(
      (list) => {
        if (live) setRules(list);
      },
      () => {
        if (live) setRules([]);
      },
    );
    return () => {
      live = false;
    };
  }, [api, filter.id]);

  const run = useCallback(
    async (key: string, label: string, write: () => Promise<void>) => {
      setBusy(true);
      try {
        await write();
        setInUse(false);
        refusals.succeed(key);
      } catch (failure) {
        if (isFilterInUse(failure)) setInUse(true);
        else refusals.fail(key, label, refusalWords(failure));
      } finally {
        setBusy(false);
      }
    },
    [refusals],
  );

  if (rules === null) return null;
  const priority = rules.find((rule) => rule.kind === 'priority');
  const keep = rules.find((rule) => rule.kind === 'keep_footage');
  const urgent = priority !== undefined && priority.params?.level === 'urgent';
  const off = rulesOffWords(rules);
  const replace = (kept: FilterRule) => {
    setRules((list) => (list ?? []).map((one) => (one.id === kept.id ? kept : one)));
  };
  const add = (kind: FilterRuleKind) => async () => {
    const made = await api.addFilterRule(filter.id, {
      kind,
      ...(kind === 'priority' ? { params: { level: 'urgent' as RulePriority } } : {}),
    });
    setRules((list) => [...(list ?? []), made]);
  };
  const remove = (rule: FilterRule) => async () => {
    await api.removeFilterRule(filter.id, rule.id);
    setRules((list) => (list ?? []).filter((one) => one.id !== rule.id));
  };
  /** Every rule on, or off for everyone with its end. */
  const turn = (on: boolean, offUntil: string | null) => async () => {
    for (const rule of rules) {
      replace(
        await api.changeFilterRule(
          filter.id,
          rule.id,
          on ? { on: true, offUntil: null } : { on: false, offUntil },
        ),
      );
    }
  };

  return (
    <SettingGroup title="For everyone" info={RULES_INFO}>
      <SettingRow label="Priority" labelFor="group" info={PRIORITY_INFO}>
        <SegmentedControl<RulePriority>
          label="Priority"
          options={[
            // Off while a rule is written: one press, one rule (no second Urgent on a double press).
            { value: 'normal', label: 'Normal', disabled: busy },
            { value: 'urgent', label: 'Urgent', disabled: busy },
          ]}
          value={urgent ? 'urgent' : 'normal'}
          saveFailure={refusals.of('priority')}
          onChange={(next) => {
            const write =
              next === 'normal'
                ? priority
                  ? remove(priority)
                  : () => Promise.resolve()
                : priority
                  ? async () => {
                      replace(
                        await api.changeFilterRule(filter.id, priority.id, {
                          offUntil: priority.offUntil,
                          params: { level: 'urgent' },
                        }),
                      );
                    }
                  : add('priority');
            void run('priority', 'Priority', write);
          }}
        />
      </SettingRow>
      <SettingRow label="Keep footage" info={KEEP_INFO}>
        {(ids) => (
          <Switch
            id={ids.controlId}
            label="Keep footage"
            hideLabel
            checked={keep !== undefined}
            disabled={busy}
            saveFailure={refusals.of('keep')}
            onChange={(on) => {
              if (on) void run('keep', 'Keep footage', add('keep_footage'));
              else if (keep) void run('keep', 'Keep footage', remove(keep));
            }}
          />
        )}
      </SettingRow>
      {rules.length > 0 && (
        <SettingRow label="Rules">
          {(ids) => (
            <Select
              id={ids.controlId}
              label="Rules"
              hideLabel
              disabled={busy}
              saveFailure={refusals.of('off')}
              options={
                off === null
                  ? OFF_FOR
                  : [{ value: 'now', label: off.replace(' for everyone', '') }, ...OFF_FOR]
              }
              value={off === null ? 'on' : 'now'}
              onChange={(event) => {
                const choice = event.target.value;
                if (choice === 'now') return;
                void run(
                  'off',
                  'The rules',
                  choice === 'on'
                    ? turn(true, null)
                    : turn(
                        false,
                        choice === 'off'
                          ? null
                          : new Date(Date.now() + Number(choice) * 3_600_000).toISOString(),
                      ),
                );
              }}
            />
          )}
        </SettingRow>
      )}
      {inUse && (
        <SettingNote>
          <strong>{SWITCH_OVER_WORDS}.</strong> {SWITCH_OVER_DETAIL}
        </SettingNote>
      )}
      {refusals.announcer}
    </SettingGroup>
  );
}
