import { createContext } from 'react';

/**
 * Where one camera's step back, play/pause, step forward and speed stand on a phone held upright:
 * a capsule at the right end of the standing scroller's playhead line (`PlayheadControls`). The
 * scroller gives the place while it draws its playhead there (a phone, no clip range on); the
 * camera's bar keeps the controls' state and renders them there through a portal. With no place,
 * the bar keeps them in its row. The reverse of `StageMenuSlot`.
 */
export interface PlayheadSlot {
  node: HTMLElement | null;
  set: (node: HTMLElement | null) => void;
}

export const PlayheadSlotContext = createContext<PlayheadSlot | null>(null);
