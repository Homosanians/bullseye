import { createContext } from 'react';

/**
 * Where the one-camera scroller of a phone held upright puts its event filter: a place held out of
 * sight by the bar's "⋯" (`StageRow`), whose row "Events on the timeline" presses the filter's own
 * button. The scroller keeps the filter's state and renders it there through a portal; the row
 * only gives the place.
 */
export interface StageMenuSlot {
  node: HTMLElement | null;
  set: (node: HTMLElement | null) => void;
}

export const StageMenuSlotContext = createContext<StageMenuSlot | null>(null);
