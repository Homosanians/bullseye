import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type {
  FilterRule,
  FilterRuleChange,
  FilterRuleKind,
  RulePriority,
  SavedFilter,
} from '../api/types';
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
const RULE_INFO: Record<FilterRuleKind, string> = {
  priority: 'Urgent comes first in the feed; it is where subscriptions start their level.',
  keep_footage: "Footage of what this filter matches is kept longer (the event's own retention).",
};
const OFF_FOR = [
  { value: '', label: 'Until turned on again' },
  { value: '1', label: 'For 1 hour' },
  { value: '24', label: 'For 24 hours' },
  { value: '168', label: 'For 7 days' },
];

/** "Off until 6 Nov, 18:00", "Off", "On". */
export function ruleStateWords(rule: FilterRule, now = Date.now()): string {
  if (rule.on) return 'On';
  if (rule.offUntil !== null && Date.parse(rule.offUntil) > now)
    return `Off for everyone until ${new Date(rule.offUntil).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })}`;
  return 'Off for everyone';
}

/**
 * The administrator's Rules of a public filter (R5): its priority (normal or urgent)
 * and keeping its footage, each on or off. "Turn off for everyone" is the owner's explicit switch,
 * with an optional end; a mute is a subscription's only. Every change is audited.
 */
export function FilterRules({ filter }: { filter: SavedFilter }) {
  const api = useApi();
  const [rules, setRules] = useState<readonly FilterRule[] | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [inUse, setInUse] = useState(false);
  const [busy, setBusy] = useState(false);
  const [offFor, setOffFor] = useState<Record<string, string>>({});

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

  const put = (rule: FilterRule, change: FilterRuleChange) =>
    run(async () => {
      // `offUntil` left out ends an off-until: the one set is always sent back.
      const kept = await api.changeFilterRule(filter.id, rule.id, {
        offUntil: rule.offUntil,
        ...change,
      });
      setRules((list) => (list ?? []).map((one) => (one.id === kept.id ? kept : one)));
    });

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

  if (rules === null) return null;
  return (
    <section className={styles.filtersSection} aria-label="Rules">
      <div className={styles.filtersSectionHead}>
        <h3 className={styles.filtersSectionTitle}>Rules</h3>
        <InfoTip about="Rules">
          For everyone who reads this filter. Administrators only; each change is audited.
        </InfoTip>
      </div>
      {(['priority', 'keep_footage'] as const).map((kind) => {
        const rule = rules.find((one) => one.kind === kind);
        if (rule === undefined)
          return (
            <div key={kind} className={styles.filtersRule}>
              <span>{RULE_WORDS[kind]}</span>
              <Button
                variant="link"
                disabled={busy}
                onClick={() => {
                  void add(kind);
                }}
              >
                Add
              </Button>
            </div>
          );
        const level = (rule.params?.level as RulePriority | undefined) ?? 'normal';
        return (
          <div
            key={kind}
            className={styles.filtersRuleCard}
            aria-label={RULE_WORDS[kind]}
            role="group"
          >
            <Switch
              label={RULE_WORDS[kind]}
              checked={rule.on}
              disabled={busy}
              after={<InfoTip about={RULE_WORDS[kind]}>{RULE_INFO[kind]}</InfoTip>}
              onChange={(on) => {
                void put(rule, on ? { on: true, offUntil: null } : { on: false });
              }}
            />
            <p className={styles.filtersNote}>{ruleStateWords(rule)}.</p>
            {kind === 'priority' && (
              <SegmentedControl<RulePriority>
                label="Priority"
                options={[
                  { value: 'normal', label: 'Normal' },
                  { value: 'urgent', label: 'Urgent' },
                ]}
                value={level}
                onChange={(next) => {
                  void put(rule, { params: { level: next } });
                }}
              />
            )}
            {rule.on && (
              <div className={styles.filtersRow}>
                <Select
                  label="Turn off for everyone"
                  options={OFF_FOR}
                  value={offFor[rule.id] ?? ''}
                  onChange={(event) => {
                    setOffFor((was) => ({ ...was, [rule.id]: event.target.value }));
                  }}
                />
                <Button
                  disabled={busy}
                  onClick={() => {
                    const hours = offFor[rule.id] ?? '';
                    void put(rule, {
                      on: false,
                      offUntil:
                        hours === ''
                          ? null
                          : new Date(Date.now() + Number(hours) * 3_600_000).toISOString(),
                    });
                  }}
                >
                  Turn off
                </Button>
              </div>
            )}
            <Button
              variant="linkDanger"
              disabled={busy}
              onClick={() => {
                void remove(rule);
              }}
            >
              Remove the rule
            </Button>
          </div>
        );
      })}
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
    </section>
  );
}
