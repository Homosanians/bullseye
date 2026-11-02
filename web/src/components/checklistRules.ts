/**
 * The rules of a list of choices where several may be ticked: one choice may stand alone
 * ("Always"), and at least one may have to stay ticked. Shared by the settings checklist and the
 * multiple `Select`, so a row and a table cell tick the same way.
 */
export interface ChecklistRules {
  /**
   * A choice that stands alone ("Always"): ticking it clears and disables the others, and
   * unticking it goes back to `otherwise`.
   */
  exclusive?: { readonly value: string; readonly otherwise: readonly string[] };
  /** At least one choice stays ticked: the last one ticked cannot be unticked. */
  keepOne?: boolean;
}

/** Whether a choice can be changed now: not one hidden by the alone choice, nor the last ticked one. */
export function choiceLocked(
  choice: string,
  ticked: ReadonlySet<string>,
  { exclusive, keepOne = false }: ChecklistRules,
): boolean {
  const alone = exclusive !== undefined && ticked.has(exclusive.value);
  return (
    (alone && choice !== exclusive.value) ||
    (keepOne && !alone && ticked.size === 1 && ticked.has(choice))
  );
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
  { exclusive, keepOne = false }: ChecklistRules,
): string[] | null {
  if (exclusive !== undefined && choice === exclusive.value) {
    return on ? [choice] : [...exclusive.otherwise];
  }
  const next = order.filter((one) => (one === choice ? on : ticked.has(one)));
  return keepOne && next.length === 0 ? null : next;
}
