import type { TFunction } from 'i18next';
import type {
  EventHit,
  SavedFilter,
  SmartSearchItem,
  SmartSearchReason,
  FilterCondition,
} from '../../api/types';
import manifest from './manifest.json';

/*
 * The words of a ranked result (1g D13, Task 13): why it is there, as a word and a score ("Top
 * colour: red, strong 0.91", "Matches your words, good 0.27"), never a bare percentage, a middle
 * dot or a code such as `upper_color`. An item with no score is unranked: it matches the other
 * filters only, and says so, never as 0.
 */

/** A score as the result says it: two decimals, the scale the model's bands are in. */
export const scoreText = (score: number) => score.toFixed(2);

/** One reason in words. */
export function reasonWords(t: TFunction, reason: SmartSearchReason): string {
  const strength = t('rankedSearch.strength', { strength: reason.word });
  const score = scoreText(reason.score);
  if (reason.kind === 'describes') return t('rankedSearch.reasonDescribes', { strength, score });
  const at = reason.label.indexOf(':');
  if (at <= 0) return t('rankedSearch.reasonOther', { strength, score });
  return t('rankedSearch.reasonAttribute', {
    attribute: t('rankedSearch.attribute', { attribute: reason.label.slice(0, at) }),
    value: t('rankedSearch.value', { value: reason.label.slice(at + 1) }),
    strength,
    score,
  });
}

/** The reasons, surest first: the first is the result's line, the rest behind its (i). */
export const reasonsInOrder = (item: SmartSearchItem): SmartSearchReason[] =>
  item.reasons.toSorted((a, b) => b.score - a.score);

/** Whether an item is ranked: it has a score. One without is the other filters' answer alone. */
export const isRanked = (item: SmartSearchItem) => item.score !== undefined;

const OWN_CONDITIONS: ReadonlySet<string> = new Set(manifest.contributes.filterConditions);

/** Whether a condition, or one inside an any-of, is one of the module's (`attribute`, `describes`). */
function holdsOwn(conditions: readonly FilterCondition[]): boolean {
  return conditions.some((condition) =>
    condition.kind === 'any_of'
      ? condition.groups.some((group) => holdsOwn(group))
      : OWN_CONDITIONS.has(condition.kind),
  );
}

/** Whether a saved filter asks what Smart search ranks: an attribute, or a sentence. */
export const filterRanks = (filter: SavedFilter | null) =>
  filter !== null && holdsOwn(filter.conditions?.all ?? []);

/** The longest a scene's clip is played from its start: the player takes 30 minutes at most. */
const SCENE_CLIP_MS = 20 * 60_000;

/**
 * A ranked item as a result the player plays: an object by its event and span, a scene from its
 * start. The ranked answer carries no label or confidence, so the result shows none.
 */
export function hitOfItem(item: SmartSearchItem, mayPlay: boolean): EventHit {
  const [source, kind] = (manifest.eventKinds[0] ?? 'server_analytics.appearance').split('.');
  const start = Date.parse(item.from);
  const end =
    item.kind === 'scene'
      ? new Date(Math.min(Date.parse(item.to), start + SCENE_CLIP_MS)).toISOString()
      : item.to;
  return {
    event: {
      id: item.id,
      source: source ?? 'server_analytics',
      kind: item.kind === 'scene' ? 'scene' : (kind ?? 'appearance'),
      cameraId: item.cameraId,
      severity: 'info',
      start: item.from,
      end,
      message: '',
    },
    details: { rule: null, objectClass: null, confidence: null, timeSource: null },
    footage: mayPlay ? 'available' : 'not-allowed',
  };
}
