import type {
  AlertRule,
  AlertRuleDraft,
  FeedFilter,
  RuleConditions,
  RulePick,
  RuleZonePick,
} from '../../api/types';

const none = <T>(): RulePick<T> => ({ include: [], leaveOut: [] });

/** A new rule's starting values: Enters, at all hours, normal, push off. */
export function newDraft(): AlertRuleDraft {
  return {
    name: '',
    enabled: true,
    conditions: {
      cameras: none(),
      zones: none<RuleZonePick>(),
      labels: none(),
      sources: none(),
      kinds: none(),
    },
    trigger: { kind: 'enters', staysSeconds: null },
    schedule: null,
    minScore: null,
    priority: 'normal',
    push: false,
    cooldownSeconds: null,
    armedOnly: false,
    ptzAwayWholeFrame: false,
  };
}

/** A saved rule as the editor edits it: a `PUT` is the whole rule, sent as it was read. */
export function draftOf(rule: AlertRule): AlertRuleDraft {
  return {
    name: rule.name,
    enabled: rule.enabled,
    conditions: structuredClone(rule.conditions),
    trigger: { ...rule.trigger },
    schedule: rule.schedule === null ? null : [...rule.schedule],
    minScore: rule.minScore,
    priority: rule.priority,
    push: rule.push,
    cooldownSeconds: rule.cooldownSeconds,
    armedOnly: rule.armedOnly,
    ptzAwayWholeFrame: rule.ptzAwayWholeFrame,
    ...(rule.builtin === null ? {} : { builtin: rule.builtin }),
  };
}

const empty = (pick: RulePick<unknown>) => pick.include.length === 0 && pick.leaveOut.length === 0;

/** A rule's conditions as the filter's fields show them: a condition that says nothing is left out. */
export function filterOf(conditions: RuleConditions): FeedFilter {
  const filter: FeedFilter = {};
  for (const key of ['cameras', 'labels', 'sources', 'kinds'] as const) {
    if (!empty(conditions[key])) filter[key] = conditions[key];
  }
  if (!empty(conditions.zones)) filter.zones = conditions.zones;
  return filter;
}

/**
 * A filter as a rule's conditions ("Make this an alert rule"): every list, empty where the filter
 * says nothing; its rules and priority are the feed's, never a rule's.
 */
export function conditionsOf(filter: FeedFilter): RuleConditions {
  return {
    cameras: structuredClone(filter.cameras ?? none()),
    zones: structuredClone(filter.zones ?? none<RuleZonePick>()),
    labels: structuredClone(filter.labels ?? none()),
    sources: structuredClone(filter.sources ?? none()),
    kinds: structuredClone(filter.kinds ?? none()),
  };
}

/** What "Make this an alert rule" hands the editor: the view's name and its filter. */
export interface RuleSeed {
  name: string;
  filter: FeedFilter;
}

const SEED_KEY = 'bullseye.alerts.ruleSeed';

/** Keeps a seed for the editor the next address opens (`#/alerts/rules/new`). */
export function keepSeed(seed: RuleSeed): void {
  window.sessionStorage.setItem(SEED_KEY, JSON.stringify(seed));
}

/** The seed kept for the editor, taken once. */
export function takeSeed(): RuleSeed | null {
  const kept = window.sessionStorage.getItem(SEED_KEY);
  window.sessionStorage.removeItem(SEED_KEY);
  if (kept === null) return null;
  try {
    const seed = JSON.parse(kept) as RuleSeed;
    return typeof seed.name === 'string' && typeof seed.filter === 'object' ? seed : null;
  } catch {
    return null;
  }
}

/** A seed as a new rule: the view's conditions and name, the rest as a new rule starts. */
export function draftFromSeed(seed: RuleSeed): AlertRuleDraft {
  return { ...newDraft(), name: seed.name, conditions: conditionsOf(seed.filter) };
}
