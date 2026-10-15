/**
 * Whether the screen may still move the focus by itself, after something the user did: only
 * while the focus is nowhere (the element that had it went away) or still inside `within`,
 * where the action that asks for the move happened. A move that comes late, once the user has
 * gone on to another control, would take the focus from under the next key.
 */
export function focusIsFree(...within: (Element | null | undefined)[]): boolean {
  const active = document.activeElement;
  if (active === null || active === document.body) return true;
  return within.some((scope) => scope?.contains(active) === true);
}
