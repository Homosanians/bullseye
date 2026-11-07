import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { FilterRule, FilterRuleKind, RulePriority, SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { InfoTip } from '../components/InfoTip';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { Switch } from '../components/Switch';
import { SWITCH_OVER_DETAIL, isFilterInUse, refusalWords } from './problems';
import styles from './filters.module.css';

export const RULE_WORDS: Record<FilterRuleKind, string> = {
  priority: 'Priority',
  keep_footage: 'Keep footage',
};
const PRIORITY_INFO =
  'Urgent comes first in the feed, and is where subscriptions start their level. Normal is no rule.';
const KEEP_INFO = "Footage of what this filter matches is kept longer (the event's own retention).";
const OFF_FOR = [
  { value: '', label: 'Until turned on again' },
  { value: '1', label: 'For 1 hour' },
  { value: '24', label: 'For 24 hours' },
  { value: '168', label: 'For 7 days' },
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
 * The administrator's Rules of a public filter (R5):
 * Priority, one Normal | Urgent choice (normal is no rule); Keep footage, one switch; and one
 * "Turn off for everyone…" that opens its end (the owner's explicit switch; a mute is a
 * subscription's only). Every change is audited.
 */
/**
 * `rows`: Then's lines: "Priority: Normal", a press opening its panel, and Keep
 * footage, a switch on its row. `priority`: the panel, Normal | Urgent and "Turn off for
 * everyone…" with its end.
 */
export function FilterRules({
  filter,
  part = 'rows',
  onOpen,
}: {
  filter: SavedFilter;
  part?: 'rows' | 'priority';
  onOpen?: () => void;
}) {
  const api = useApi();
  const [rules, setRules] = useState<readonly FilterRule[] | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [inUse, setInUse] = useState(false);
  const [busy, setBusy] = useState(false);
  const [choosingOff, setChoosingOff] = useState(false);
  const [offFor, setOffFor] = useState('');

  useEffect(() => {
    let live = true;
    api.listFilterRules(filter.id).then(
      (list) => {
        if (live) setRules(list);
      },
      (failure: unknown) => {
        if (live) {
          setRules([]);
          setRefusal(refusalWords(failure));
        }
      },
    );
    return () => {
      live = false;
    };
  }, [api, filter.id]);

  const run = useCallback(async (write: () => Promise<void>) => {
    setBusy(true);
    setRefusal(null);
    try {
      await write();
      setInUse(false);
    } catch (failure) {
      if (isFilterInUse(failure)) setInUse(true);
      else setRefusal(refusalWords(failure));
    } finally {
      setBusy(false);
    }
  }, []);

  if (rules === null) return null;
  const priority = rules.find((rule) => rule.kind === 'priority');
  const keep = rules.find((rule) => rule.kind === 'keep_footage');
  const urgent = priority !== undefined && priority.params?.level === 'urgent';
  const off = rulesOffWords(rules);
  const replace = (kept: FilterRule) => {
    setRules((list) => (list ?? []).map((one) => (one.id === kept.id ? kept : one)));
  };
  const add = (kind: FilterRuleKind) =>
    run(async () => {
      const made = await api.addFilterRule(filter.id, {
        kind,
        ...(kind === 'priority' ? { params: { level: 'urgent' as RulePriority } } : {}),
      });
      setRules((list) => [...(list ?? []), made]);
    });
  const remove = (rule: FilterRule) =>
    run(async () => {
      await api.removeFilterRule(filter.id, rule.id);
      setRules((list) => (list ?? []).filter((one) => one.id !== rule.id));
    });
  /** Every rule on, or off for everyone with its end. */
  const turn = (on: boolean, offUntil: string | null) =>
    run(async () => {
      for (const rule of rules) {
        replace(
          await api.changeFilterRule(
            filter.id,
            rule.id,
            on ? { on: true, offUntil: null } : { on: false, offUntil },
          ),
        );
      }
    });

  const notes = (
    <>
      {inUse && (
        <p role="status" className={styles.filtersNote}>
          <strong>Editing comes with the switch-over.</strong> {SWITCH_OVER_DETAIL}
        </p>
      )}
      {refusal !== null && (
        <p role="alert" className={styles.filtersError}>
          {refusal}
        </p>
      )}
    </>
  );
  if (part === 'rows') {
    const value = `${urgent ? 'Urgent' : 'Normal'}${off === null ? '' : `, ${off.toLowerCase()}`}`;
    return (
      <section className={styles.filtersThen} aria-label="Rules">
        <button
          type="button"
          className={styles.filtersSettingRow}
          aria-label={`Priority: ${value}`}
          onClick={onOpen}
        >
          <span className={styles.filtersSettingLabel}>Priority</span>
          <span className={styles.filtersSettingValue}>{value}</span>
        </button>
        <div className={styles.filtersSettingRow} data-static="">
          <Switch
            label="Keep footage"
            checked={keep !== undefined}
            disabled={busy}
            after={<InfoTip about="Keep footage">{KEEP_INFO}</InfoTip>}
            onChange={(on) => {
              if (on) void add('keep_footage');
              else if (keep) void remove(keep);
            }}
          />
        </div>
        {notes}
      </section>
    );
  }
  return (
    <section className={styles.filtersSection} aria-label="Rules">
      <p className={styles.filtersNote}>
        For everyone who reads this filter. Administrators only; each change is audited.
      </p>
      <div className={styles.filtersRow}>
        <SegmentedControl<RulePriority>
          label="Priority"
          options={[
            { value: 'normal', label: 'Normal' },
            { value: 'urgent', label: 'Urgent' },
          ]}
          value={urgent ? 'urgent' : 'normal'}
          onChange={(next) => {
            if (next === 'normal') {
              if (priority) void remove(priority);
            } else if (priority) {
              void run(async () => {
                replace(
                  await api.changeFilterRule(filter.id, priority.id, {
                    offUntil: priority.offUntil,
                    params: { level: 'urgent' },
                  }),
                );
              });
            } else void add('priority');
          }}
        />
        <InfoTip about="Priority">{PRIORITY_INFO}</InfoTip>
      </div>
      {rules.length > 0 &&
        (off !== null ? (
          <div className={styles.filtersRow}>
            <span className={styles.filtersNote}>{off}</span>
            <Button
              disabled={busy}
              onClick={() => {
                void turn(true, null);
              }}
            >
              Turn on
            </Button>
          </div>
        ) : choosingOff ? (
          <div className={styles.filtersRow}>
            <Select
              label="Until"
              options={OFF_FOR}
              value={offFor}
              onChange={(event) => {
                setOffFor(event.target.value);
              }}
            />
            <Button
              disabled={busy}
              onClick={() => {
                setChoosingOff(false);
                void turn(
                  false,
                  offFor === ''
                    ? null
                    : new Date(Date.now() + Number(offFor) * 3_600_000).toISOString(),
                );
              }}
            >
              Turn off
            </Button>
            <Button
              variant="link"
              onClick={() => {
                setChoosingOff(false);
              }}
            >
              Cancel
            </Button>
          </div>
        ) : (
          <Button
            className={styles.filtersMore}
            disabled={busy}
            onClick={() => {
              setChoosingOff(true);
            }}
          >
            Turn off for everyone…
          </Button>
        ))}
      {notes}
    </section>
  );
}
