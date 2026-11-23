import type { HealthSpan } from '../../api/types';

/** The states the strip draws; one this build does not know is drawn, and said, as recording. */
export const HEALTH_STATES = ['recording', 'low_quality', 'down', 'flapping', 'gap'] as const;
export type HealthState = (typeof HEALTH_STATES)[number];

/**
 * How many spans the strip shows at most, a hard cap: a camera that drops every few minutes for a
 * month is never thousands of tab stops (`foldSpans`).
 */
export const HEALTH_STRIP_SLOTS = 120;

/** Worst first: the colour a folded span takes, and the order its tooltip lists its parts in. */
const WORST: readonly HealthState[] = ['down', 'flapping', 'gap', 'low_quality', 'recording'];

export const healthStateOf = (span: HealthSpan): HealthState =>
  (HEALTH_STATES as readonly string[]).includes(span.state)
    ? (span.state as HealthState)
    : 'recording';

/** One span as the strip draws it: one state, or several folded together (`mixed`). */
export interface ShownSpan {
  fromMs: number;
  toMs: number;
  state: HealthState | 'mixed';
  /** The colour: the state itself, or a folded span's worst part. */
  worst: HealthState;
  /** Each state's time inside it, worst first, exact to the millisecond. */
  parts: { state: HealthState; ms: number }[];
}

/**
 * The spans as the strip draws them, never more than `slots`. A span at least `1/w` of the range
 * is drawn alone, where `w = floor((slots - 1) / 2)`; narrower ones next to each other fold into
 * one, until the fold is that wide. At most `w` items are that wide, and at most `w + 1` shorter
 * folds lie between and after them, so there are at most `2w + 1 <= slots` (59 wide and 60 short
 * for 120). A fold of one state is that state; of several, `mixed`, coloured by its worst part, its
 * parts said in its tooltip. The time in each state is kept exactly: only the drawing is coarser.
 */
export function foldSpans(
  spans: readonly HealthSpan[],
  lengthMs: number,
  slots = HEALTH_STRIP_SLOTS,
): ShownSpan[] {
  const narrow = lengthMs / Math.max(1, Math.floor((slots - 1) / 2));
  const out: ShownSpan[] = [];
  let group: { fromMs: number; toMs: number; parts: Map<HealthState, number> } | null = null;

  const flush = () => {
    if (group === null) return;
    const parts = WORST.filter((state) => group?.parts.has(state)).map((state) => ({
      state,
      ms: group?.parts.get(state) ?? 0,
    }));
    const [worst] = parts;
    if (worst !== undefined) {
      out.push({
        fromMs: group.fromMs,
        toMs: group.toMs,
        state: parts.length === 1 ? worst.state : 'mixed',
        worst: worst.state,
        parts,
      });
    }
    group = null;
  };

  for (const span of spans) {
    const fromMs = Date.parse(span.from);
    const toMs = Date.parse(span.to);
    const state = healthStateOf(span);
    const ms = toMs - fromMs;
    if (ms >= narrow) {
      flush();
      out.push({ fromMs, toMs, state, worst: state, parts: [{ state, ms }] });
      continue;
    }
    group ??= { fromMs, toMs, parts: new Map() };
    group.toMs = toMs;
    group.parts.set(state, (group.parts.get(state) ?? 0) + ms);
    if (group.toMs - group.fromMs >= narrow) flush();
  }
  flush();
  return out;
}
