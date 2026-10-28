import type { ReactNode } from 'react';
import screens from '../screens.module.css';

export interface GridTimelineDockProps {
  /**
   * Where the grid's scroller is drawn (`liveLayout`): in place beside or above the pictures, or
   * out of sight on a phone held upright, where the grid is today's Alerts and the cameras.
   */
  mode: 'column' | 'row' | 'hidden';
  children: ReactNode;
}

/**
 * Where the Live grid keeps its time scroller. On a wide screen and on an upright tablet it is
 * drawn in place (a column beside the pictures, or a row above them). On a phone held upright the
 * owner wants the cameras without a timeline (2026-10-28): the scroller stays mounted out of sight
 * and inert, because the grid's Playback reads the footage it loads.
 */
export function GridTimelineDock({ mode, children }: GridTimelineDockProps) {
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
    <div className={screens.gridScroller} data-testid="grid-scroller">
      {children}
    </div>
  );
}
