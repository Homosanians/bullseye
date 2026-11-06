import { useEffect, useRef, useState, type RefObject } from 'react';

const NO_REGION: RefObject<HTMLElement | null> = { current: null };

/** Keys typed into a field, a slider's arrows, a menu's or a list box's are theirs, not the page's. */
export function ownsArrows(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  if (target.isContentEditable || ['INPUT', 'SELECT', 'TEXTAREA'].includes(target.tagName)) {
    return true;
  }
  return (
    target.closest(
      '[role="slider"], [role="combobox"], [role="listbox"], [role="option"], [role="menu"], [role="menuitem"], [role="tree"], [role="treeitem"], [role="radiogroup"], [role="tablist"]',
    ) !== null
  );
}

export interface Selection {
  /** The result selected: the one asked for while it is listed, else the first (the newest). */
  selectedId: string | null;
  select: (id: string) => void;
}

/** The result's row in `root`, by its id. */
function rowOf(root: ParentNode, id: string): HTMLElement | undefined {
  return [...root.querySelectorAll<HTMLElement>('[data-event-id]')].find(
    (element) => element.dataset.eventId === id,
  );
}

/**
 * The selection of the Events page's results (E-R5), by id, over `ids` in the order they are
 * shown (urgent alerts first, then the newest): the first is selected on open and for each new
 * list or search (`key`); a live update keeps the one selected while it is still listed. Up and
 * Down move it while the focus is in the results (`region`), not in a field, a slider, a menu or
 * a list of its own there, nor under a dialog; elsewhere the arrows are the page's. The focus goes
 * with the selection (a roving focus), and the row comes into view. Off (`enabled` false: a phone,
 * or results still being replaced), nothing is selected.
 */
export function useSelection(
  ids: readonly string[],
  key: string,
  enabled: boolean,
  region: RefObject<HTMLElement | null> = NO_REGION,
): Selection {
  const [held, setHeld] = useState<{ key: string; id: string | null }>({ key, id: null });
  if (held.key !== key) setHeld({ key, id: null });
  const asked = held.key === key ? held.id : null;
  // The first selected is held as chosen, so a new result above it does not take its place.
  const first = ids[0];
  if (
    enabled &&
    held.key === key &&
    (asked === null || !ids.includes(asked)) &&
    first !== undefined
  ) {
    setHeld({ key, id: first });
  }
  const selectedId = !enabled
    ? null
    : asked !== null && ids.includes(asked)
      ? asked
      : (ids[0] ?? null);

  const latest = useRef({ ids, selectedId, key });
  useEffect(() => {
    latest.current = { ids, selectedId, key };
  });
  // The next selection was made by the keys: the focus follows it.
  const byKeys = useRef(false);

  useEffect(() => {
    const root = region.current;
    if (!enabled || root === null) return;
    function onKeyDown(event: KeyboardEvent) {
      if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
      if (event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey) return;
      if (ownsArrows(event.target)) return;
      if (document.querySelector('[aria-modal="true"]')) return;
      const { ids: now, selectedId: at, key: current } = latest.current;
      if (now.length === 0) return;
      const index = at === null ? -1 : now.indexOf(at);
      const next =
        event.key === 'ArrowDown'
          ? now[Math.min(index + 1, now.length - 1)]
          : now[Math.max(index - 1, 0)];
      if (next === undefined) return;
      event.preventDefault();
      byKeys.current = true;
      setHeld({ key: current, id: next });
    }
    root.addEventListener('keydown', onKeyDown);
    return () => {
      root.removeEventListener('keydown', onKeyDown);
    };
  }, [enabled, region]);

  // The row selected comes into view (the nearest edge; nothing moves when it is in view already),
  // and takes the focus when the keys moved to it.
  useEffect(() => {
    if (selectedId === null) return;
    const row = rowOf(region.current ?? document, selectedId);
    if (row === undefined) return;
    if (typeof row.scrollIntoView === 'function') row.scrollIntoView({ block: 'nearest' });
    if (byKeys.current) {
      byKeys.current = false;
      row.querySelector<HTMLElement>('button, a[href]')?.focus({ preventScroll: true });
    }
  }, [selectedId, region]);

  return {
    selectedId,
    select: (id: string) => {
      setHeld({ key, id });
    },
  };
}
