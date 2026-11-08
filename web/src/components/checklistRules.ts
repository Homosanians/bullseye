/**
 * The rules of a list of choices where several may be ticked, and of a setting that is either one
 * choice alone or a set of the others ("Always", or some of Motion, Camera events, Sound). The
 * alone choice is never a box in the list (an exclusive option inside a
 * multi-select is a component used outside its purpose): it is the first of two radios, and the
 * set is the boxes under the second (`AloneOrSome`).
 */
export interface ChecklistRules {
  /** At least one choice stays ticked: the last one ticked cannot be unticked. */
  keepOne?: boolean;
}

/** Whether a choice can be changed now: not the last ticked one when one must stay. */
export function choiceLocked(
  choice: string,
  ticked: ReadonlySet<string>,
  { keepOne = false }: ChecklistRules,
): boolean {
  return keepOne && ticked.size === 1 && ticked.has(choice);
}

/**
 * The ticked values after one choice is ticked or unticked, in the order of `order`; null when the
 * rules refuse the change (the last one ticked).
 */
export function toggleChoice(
  order: readonly string[],
  ticked: ReadonlySet<string>,
  choice: string,
  on: boolean,
  { keepOne = false }: ChecklistRules,
): string[] | null {
  const next = order.filter((one) => (one === choice ? on : ticked.has(one)));
  return keepOne && next.length === 0 ? null : next;
}

/**
 * A value that is one choice alone or a set of the others, on the wire as one list of words: the
 * alone value by itself (`["always"]`), or the set (`["motion", "sound"]`). The server keeps that
 * shape; only the screen splits it in two.
 */
export interface AloneOrSomeRule {
  /** The value that stands alone. */
  alone: string;
  /** The set taken when the alone choice is left and no earlier set is known (the default). */
  otherwise: readonly string[];
  /** The values of the set, in the order they are shown and sent. */
  order: readonly string[];
}

/** The wire value read as the alone choice or a set, the set in `order` whatever order it was stored in. */
export function readAloneOrSome(
  value: unknown,
  { alone, order }: AloneOrSomeRule,
): { alone: boolean; some: string[] } {
  const values = Array.isArray(value) ? value.map(String) : [];
  return {
    alone: values.includes(alone),
    some: order.filter((one) => values.includes(one)),
  };
}

/** The wire value for the alone choice, or for a set (in `order`). */
export function writeAloneOrSome(
  alone: boolean,
  some: readonly string[],
  rule: AloneOrSomeRule,
): string[] {
  return alone ? [rule.alone] : rule.order.filter((one) => some.includes(one));
}
