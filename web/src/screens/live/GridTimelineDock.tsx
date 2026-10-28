import type { ReactNode } from 'react';
import screens from '../screens.module.css';

export interface GridTimelineDockProps {
  /**
   * Where the grid's scroller is drawn (`liveLayout`): in place beside or above the pictures, out
   * of sight on a phone held upright, where the grid is today's Alerts and the cameras, or standing
   * under a compact block of the cameras there.
   */
  mode: 'column' | 'row' | 'hidden' | 'phoneVertical';
  children: ReactNode;
}

/**
 * Where the Live grid keeps its time scroller. On a wide screen and on an upright tablet it is
 * drawn in place (a column beside the pictures, or a row above them). On a phone held upright the
 * owner wants the cameras without a timeline (2026-10-28): the scroller stays mounted out of sight
 * and inert, because the grid's Playback reads the footage it loads. Where View options ask for it,
 * and while the grid plays a recording, it stands in the rest of the height under a compact block
 * of the cameras, as the one-camera view's does.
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
    <div
      className={screens.gridScroller}
      data-phone-vertical={mode === 'phoneVertical' ? '' : undefined}
      data-testid="grid-scroller"
    >
      {children}
    </div>
  );
}
