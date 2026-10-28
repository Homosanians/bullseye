import { useLayoutEffect, useRef, type ReactNode } from 'react';
import screens from '../screens.module.css';

export interface GridTimelineDockProps {
  /**
   * Where the grid's scroller is drawn (`liveLayout`): in place beside or above the pictures, or
   * out of sight on a phone held upright, where the grid is today's Alerts and the cameras, or
   * docked under them there.
   */
  mode: 'column' | 'row' | 'hidden' | 'docked';
  children: ReactNode;
}

/**
 * Where the Live grid keeps its time scroller. On a wide screen and on an upright tablet it is
 * drawn in place (a column beside the pictures, or a row above them). On a phone held upright the
 * owner wants the cameras without a timeline (2026-10-28): the scroller stays mounted out of sight
 * and inert, because the grid's Playback reads the footage it loads. View options dock it under
 * the cameras there, always open and not a sheet; the grid playing a recording
 * docks it whatever they say.
 */
export function GridTimelineDock({ mode, children }: GridTimelineDockProps) {
  const dock = useRef<HTMLDivElement>(null);
  // Docked, its height is the page's `--grid-dock-height`: the grid's Playback bar sticks right above it.
  useLayoutEffect(() => {
    const node = dock.current;
    const page = node?.parentElement;
    if (mode !== 'docked' || !node || !page) return;
    const tell = () => {
      page.style.setProperty('--grid-dock-height', `${String(node.offsetHeight)}px`);
    };
    tell();
    const watch = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(tell);
    watch?.observe(node);
    return () => {
      watch?.disconnect();
      page.style.removeProperty('--grid-dock-height');
    };
  }, [mode]);
  if (mode === 'hidden') {
    return (
      <div
        className={screens.gridScrollerAway}
        aria-hidden="true"
        inert
        data-testid="grid-scroller"
      >
        {children}
      </div>
    );
  }
  return (
    <div
      ref={dock}
      className={screens.gridScroller}
      data-docked={mode === 'docked' ? '' : undefined}
      data-testid="grid-scroller"
    >
      {children}
    </div>
  );
}
