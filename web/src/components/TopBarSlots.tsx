import {
  createContext,
  use,
  useCallback,
  useLayoutEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import { createPortal } from 'react-dom';

interface Slots {
  start: HTMLElement | null;
  end: HTMLElement | null;
  setStart: (element: HTMLElement | null) => void;
  setEnd: (element: HTMLElement | null) => void;
  /** Whether some mounted slot stands in for the page name (on a phone). */
  replaceTitle: boolean;
  /** Adds or removes one slot that replaces the title (a count, so two do not clear each other). */
  changeReplaceTitle: (by: 1 | -1) => void;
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
  const [replacers, setReplacers] = useState(0);
  const changeReplaceTitle = useCallback((by: 1 | -1) => {
    setReplacers((count) => count + by);
  }, []);
  const value = useMemo(
    () => ({
      start,
      end,
      setStart,
      setEnd,
      replaceTitle: replacers > 0,
      changeReplaceTitle,
    }),
    [start, end, replacers, changeReplaceTitle],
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
 * phone, when the slot has content; the page's h1 stays for screen readers.
 *
 * Mind two things of a portal. Events from the slot's controls bubble through the React tree to
 * the screen's own handlers (a click or key handler on the screen's container sees them). And on
 * the very first render of the app the slot's element is not there yet, so the slot renders
 * nothing and a mount effect of a parent cannot find a ref in it; it appears in the next commit.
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
  const changeReplaceTitle = slots?.changeReplaceTitle;
  // A layout effect: the title gives way before the first paint, with no frame of both.
  useLayoutEffect(() => {
    if (!replaceTitle || at !== 'start' || !changeReplaceTitle) return undefined;
    changeReplaceTitle(1);
    return () => {
      changeReplaceTitle(-1);
    };
  }, [at, replaceTitle, changeReplaceTitle]);
  const target = at === 'start' ? slots?.start : slots?.end;
  return target ? createPortal(children, target) : null;
}
