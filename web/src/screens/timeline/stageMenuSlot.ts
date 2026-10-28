import { createContext } from 'react';

/**
 * Where the one-camera scroller of a phone held upright puts its event filter: a place in the
 * tray of the bar's "⋯". The scroller keeps the filter's state and renders
 * it there through a portal; the tray only gives the place.
 */
export interface StageMenuSlot {
  node: HTMLElement | null;
  set: (node: HTMLElement | null) => void;
}

export const StageMenuSlotContext = createContext<StageMenuSlot | null>(null);
