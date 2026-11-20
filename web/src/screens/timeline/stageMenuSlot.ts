import { createContext } from 'react';

/**
 * Where the one-camera scroller of a phone held upright puts its event filter:
 * the last place of the bar's row, which scrolls sideways (`StageRow`). The
 * scroller keeps the filter's state and renders it there through a portal; the row only gives the
 * place.
 */
export interface StageMenuSlot {
  node: HTMLElement | null;
  set: (node: HTMLElement | null) => void;
}

export const StageMenuSlotContext = createContext<StageMenuSlot | null>(null);
