import type { AlertRuleDraft, RulePriority } from '../../api/types';

/** The built-in rule's words, as the server says them. */
export const CAMERA_EVENTS_WORDS = 'Camera events ticked in the Alert column of Event types';

const title = (label: string) => label.charAt(0).toUpperCase() + label.slice(1);

/**
 * A rule in a few words, as the server's `SummaryOf` says a saved one (the Rules tab lists that):
 * what, how, where, and on how many cameras. The editor says the draft so, as it is changed.
 * `zoneName` names a zone picked by id; "a zone" when it is not known.
 */
export function ruleWords(
  draft: Pick<AlertRuleDraft, 'conditions' | 'trigger' | 'builtin'>,
  zoneName: (id: string) => string | undefined = () => undefined,
): string {
  if (draft.builtin === 'camera_events') return CAMERA_EVENTS_WORDS;
  const { conditions, trigger } = draft;
  const what =
    conditions.labels.include.length > 0
      ? conditions.labels.include.map(title).join(', ')
      : 'Any object';
  const stays = trigger.kind === 'stays' && trigger.staysSeconds !== null;
  const how = stays ? `stays ${String(trigger.staysSeconds)} s` : 'enters';
  const zones = conditions.zones.include;
  const where =
    zones.length > 0
      ? zones.map((pick) => pick.name ?? zoneName(pick.id ?? '') ?? 'a zone').join(', ')
      : 'anywhere';
  const count = conditions.cameras.include.length;
  const cameras =
    count === 0 ? 'every camera' : count === 1 ? '1 camera' : `${String(count)} cameras`;
  return zones.length > 0
    ? `${what} ${how} ${where}, on ${cameras}`
    : `${what} ${stays ? how : 'seen'} ${where}, on ${cameras}`;
}

export const PRIORITY_WORDS: Record<RulePriority, string> = { normal: 'Normal', urgent: 'Urgent' };
