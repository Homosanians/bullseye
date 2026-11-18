import type {
  EventHit,
  SavedFilter,
  SmartSearchItem,
  SmartSearchReason,
  FilterCondition,
} from '../../api/types';
import manifest from './manifest.json';

/** A scene's source: the module's own, so it is no detector's event (its What and Length are the module's words). */
const SCENE_SOURCE = manifest.id;
import { attributeName, strengthWord, valueName, type SmartSearchT } from './words';

/*
 * The words of a ranked result (1g D13, Task 13): why it is there, as a word and a score ("Top
 * colour: red, strong 0.91", "Matches your words, good 0.27", and "possible 0.12" for a match
 * under good), never a bare percentage, a middle dot or a code such as `upper_color`. An item with no score is unranked: it matches the other
 * filters only, and says so, never as 0.
 */

/** A score as the result says it: two decimals, the scale the model's bands are in. */
export const scoreText = (score: number) => score.toFixed(2);

/** One reason in words; an attribute or value this app has no words for is said as a condition matched. */
export function reasonWords(t: SmartSearchT, reason: SmartSearchReason): string {
  const strength = strengthWord(t, reason.word);
  const score = scoreText(reason.score);
  if (reason.kind === 'describes') return t('search.reasonDescribes', { strength, score });
  if (reason.kind === 'similar') return t('search.reasonSimilar', { strength, score });
  const at = reason.label.indexOf(':');
  const attribute = at <= 0 ? null : reason.label.slice(0, at);
  const name = attribute === null ? null : attributeName(t, attribute);
  const value = attribute === null ? null : valueName(t, attribute, reason.label.slice(at + 1));
  if (name === null || value === null) return t('search.reasonOther', { strength, score });
  return t('search.reasonAttribute', { attribute: name, value, strength, score });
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

/** Whether a saved filter holds what Smart search matches: an attribute, or a sentence. */
export const filterAsks = (filter: SavedFilter | null) =>
  filter !== null && holdsOwn(filter.conditions?.all ?? []);

/** The longest a scene's clip is played from its start: the player takes 30 minutes at most. */
const SCENE_CLIP_MS = 20 * 60_000;

/**
 * A ranked item as a result (`clip`: as the player plays it, a scene from its start for at most
 * a clip's length; the result itself keeps its whole span): an object is its own event, by the type and label the answer gives (a
 * person reads "Person" as any other result of its event); a scene is the module's own result,
 * played from its start. An older box that sends no type leaves the object as a detection of its label.
 */
export function hitOfItem(
  item: SmartSearchItem,
  mayPlay: boolean,
  { clip = false }: { clip?: boolean } = {},
): EventHit {
  const type =
    item.kind === 'scene'
      ? `${SCENE_SOURCE}.scene`
      : (item.type ?? `server_analytics.${item.label ?? 'object'}`);
  const dot = type.indexOf('.');
  const start = Date.parse(item.from);
  const end =
    item.kind === 'scene' && clip
      ? new Date(Math.min(Date.parse(item.to), start + SCENE_CLIP_MS)).toISOString()
      : item.to;
  return {
    event: {
      id: item.id,
      source: dot > 0 ? type.slice(0, dot) : type,
      kind: dot > 0 ? type.slice(dot + 1) : type,
      cameraId: item.cameraId,
      severity: 'info',
      start: item.from,
      end,
      message: '',
    },
    details: {
      rule: null,
      objectClass: item.label ?? null,
      confidence: null,
      timeSource: null,
      objectId: item.objectId ?? null,
    },
    footage: mayPlay ? 'available' : 'not-allowed',
  };
}
