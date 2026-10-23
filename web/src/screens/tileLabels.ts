import { useCallback, useEffect, useReducer, useRef } from 'react';

/*
 * When a tile shows its label: the camera's name and its state (`liveview.labels`, Task 63).
 *
 * - always: both, all the time.
 * - hover: the name and "Live" while the pointer is over the tile, it has the keyboard focus, or
 *   it was tapped (TAP_SHOW_MS). Any state besides Live shows all the time, with the name beside
 *   it, so that a problem is never hidden and you know which camera it is.
 * - off: no name and no "Live". A state besides Live is a compact badge, its word only, in the
 *   same corner; pointing at the tile shows the name too.
 *
 * Whatever is chosen, the text stays in the page for a screen reader (the tile hides it with
 * opacity, or visually only); this module decides what is *seen*.
 */

export const LABEL_MODES = ['always', 'hover', 'off'] as const;
export type LabelMode = (typeof LABEL_MODES)[number];
export const DEFAULT_LABELS: LabelMode = 'always';

/** How long a tap on a touch screen shows the name. */
export const TAP_SHOW_MS = 3000;

/** A mode from a settings value; anything unknown is the default. */
export function asLabelMode(value: unknown): LabelMode {
  return LABEL_MODES.find((known) => known === value) ?? DEFAULT_LABELS;
}

/** What draws the tile's attention to it right now. */
export interface Engagement {
  pointer: boolean;
  focus: boolean;
  tapped: boolean;
}

export const IDLE: Engagement = { pointer: false, focus: false, tapped: false };

export type EngagementEvent =
  'pointerEnter' | 'pointerLeave' | 'focusIn' | 'focusOut' | 'tap' | 'tapEnd';

export function reduceEngagement(state: Engagement, event: EngagementEvent): Engagement {
  switch (event) {
    case 'pointerEnter':
      return { ...state, pointer: true };
    case 'pointerLeave':
      return { ...state, pointer: false };
    case 'focusIn':
      return { ...state, focus: true };
    case 'focusOut':
      return { ...state, focus: false };
    case 'tap':
      return { ...state, tapped: true };
    case 'tapEnd':
      return { ...state, tapped: false };
  }
}

export const isEngaged = (engagement: Engagement): boolean =>
  engagement.pointer || engagement.focus || engagement.tapped;

/** What the label shows. */
export interface LabelView {
  /** False: the label is faded out (its text stays in the page for a screen reader). */
  visible: boolean;
  /** The name is seen; false: it is for a screen reader only (the compact badge). */
  name: boolean;
  /** The state word is seen. */
  status: boolean;
  /** The state alone, as a compact badge. */
  badge: boolean;
}

/** `live` is true only for the state Live: every other state, a recording included, is not. */
export function labelView(mode: LabelMode, live: boolean, engaged: boolean): LabelView {
  if (mode === 'always') return { visible: true, name: true, status: true, badge: false };
  if (mode === 'hover') {
    // A state besides Live always shows, the name beside it; Live shows with the pointer.
    return { visible: engaged || !live, name: true, status: true, badge: false };
  }
  // Off.
  if (engaged) return { visible: true, name: true, status: !live, badge: false };
  if (!live) return { visible: true, name: false, status: true, badge: true };
  // Faded out, but laid out as it would be if shown, so that it does not jump while fading.
  return { visible: false, name: true, status: false, badge: false };
}

/** True when the focus came by keyboard (`:focus-visible`); a browser without it counts as keyboard. */
function keyboardFocus(target: EventTarget): boolean {
  const element = target as Partial<Element>;
  if (typeof element.matches !== 'function') return true;
  try {
    return element.matches(':focus-visible');
  } catch {
    return true;
  }
}

/**
 * Follows what draws attention to a tile: spread `handlers` on the tile's element. A tap on a
 * touch screen counts for TAP_SHOW_MS. Only a mouse or pen counts as hovering: a touch also
 * fires enter and leave around a tap, and those are not a pointer resting on the tile.
 */
export function useEngagement() {
  const [engagement, dispatch] = useReducer(reduceEngagement, IDLE);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
    },
    [],
  );
  const tap = useCallback(() => {
    if (timer.current !== null) clearTimeout(timer.current);
    dispatch('tap');
    timer.current = setTimeout(() => {
      timer.current = null;
      dispatch('tapEnd');
    }, TAP_SHOW_MS);
  }, []);
  const handlers = {
    onPointerEnter: (event: { pointerType: string }) => {
      if (event.pointerType !== 'touch') dispatch('pointerEnter');
    },
    onPointerLeave: (event: { pointerType: string }) => {
      if (event.pointerType !== 'touch') dispatch('pointerLeave');
    },
    onPointerDown: (event: { pointerType: string }) => {
      if (event.pointerType === 'touch') tap();
    },
    onFocus: (event: { target: EventTarget }) => {
      // Only the keyboard's focus engages: a tap or a click focuses the button over the picture
      // too, and must not keep the label up past the tap's three seconds.
      if (keyboardFocus(event.target)) dispatch('focusIn');
    },
    onBlur: (event: {
      relatedTarget: EventTarget | null;
      currentTarget: { contains: (node: Node | null) => boolean };
    }) => {
      if (!event.currentTarget.contains(event.relatedTarget as Node | null)) dispatch('focusOut');
    },
  };
  return { engagement, handlers };
}
