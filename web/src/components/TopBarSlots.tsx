import { createContext, use, useEffect, useMemo, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';

interface Slots {
  start: HTMLElement | null;
  end: HTMLElement | null;
  setStart: (element: HTMLElement | null) => void;
  setEnd: (element: HTMLElement | null) => void;
  /** Whether some mounted slot stands in for the page name (on a phone). */
  replaceTitle: boolean;
  setReplaceTitle: (replace: boolean) => void;
}

const SlotsContext = createContext<Slots | null>(null);

/**
 * Lets the current screen fill the top bar. The shell passes `startSlotRef` and `endSlotRef`
 * (from `useTopBarSlotTargets`) to the top bar; a screen renders a `TopBarSlot` anywhere in its
 * tree.
 */
export function TopBarSlotsProvider({ children }: { children: ReactNode }) {
  const [start, setStart] = useState<HTMLElement | null>(null);
  const [end, setEnd] = useState<HTMLElement | null>(null);
  const [replaceTitle, setReplaceTitle] = useState(false);
  const value = useMemo(
    () => ({ start, end, setStart, setEnd, replaceTitle, setReplaceTitle }),
    [start, end, replaceTitle],
  );
  return <SlotsContext value={value}>{children}</SlotsContext>;
}

/** For the shell: the refs of the top bar's two slots, and whether the title gives way. */
export function useTopBarSlotTargets() {
  const slots = use(SlotsContext);
  return {
    startSlotRef: slots?.setStart,
    endSlotRef: slots?.setEnd,
    replaceTitle: slots?.replaceTitle ?? false,
  };
}

/**
 * Renders its children into the top bar's start or end slot while it is mounted. A portal keeps
 * the caller's React tree and refs. `replaceTitle` (start slot) takes the page name's place on a
 * phone; the page's h1 stays for screen readers.
 */
export function TopBarSlot({
  at,
  replaceTitle = false,
  children,
}: {
  at: 'start' | 'end';
  replaceTitle?: boolean;
  children: ReactNode;
}) {
  const slots = use(SlotsContext);
  const setReplaceTitle = slots?.setReplaceTitle;
  useEffect(() => {
    if (!replaceTitle || at !== 'start' || !setReplaceTitle) return undefined;
    setReplaceTitle(true);
    return () => {
      setReplaceTitle(false);
    };
  }, [at, replaceTitle, setReplaceTitle]);
  const target = at === 'start' ? slots?.start : slots?.end;
  return target ? createPortal(children, target) : null;
}
