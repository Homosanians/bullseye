/*
 * The keyboard map of the one-camera view: which key does what in Live and in Playback, and
 * when a key is left alone (a text field, the scroller's slider and menus have their own keys).
 * The letters and signs go by `shortcutKey`: the character on the keycap, or the key's place on a
 * layout that types no Latin there (Russian: L types "д"). The map is pure; `useStageKeys` listens.
 */
import { useEffect, useRef } from 'react';
import { shortcutKey } from './shortcutKey';

export type StageMode = 'live' | 'playback';
export type Direction = 'back' | 'forward';

export type StageKeyAction =
  | { type: 'togglePause' }
  | { type: 'live' }
  | { type: 'step'; direction: Direction }
  | { type: 'stepMinute'; direction: Direction }
  | { type: 'frame'; direction: Direction }
  | { type: 'speed'; direction: Direction }
  | { type: 'nextRecording' }
  | { type: 'previousRecording' }
  | { type: 'stats' }
  | { type: 'clipStart' }
  | { type: 'clipEnd' };

/** The part of a keyboard event the map reads. */
export interface KeyEventLike {
  key: string;
  /** The key's place on the keyboard, whatever the layout ("KeyL", "Comma"): read for a non-Latin layout. */
  code: string;
  shiftKey: boolean;
  ctrlKey: boolean;
  altKey: boolean;
  metaKey: boolean;
  defaultPrevented: boolean;
  isComposing?: boolean;
  repeat?: boolean;
  target: EventTarget | null;
}

/** Things that keep their own keys: fields, the scroller's slider, menus, radio groups, dialogs. */
const OWN_KEYS =
  'input, textarea, select, [contenteditable]:not([contenteditable="false"]), [role="slider"], ' +
  '[role="menu"], [role="menuitem"], [role="menuitemradio"], [role="listbox"], [role="option"], ' +
  '[role="combobox"], [role="radio"], [role="radiogroup"], [role="textbox"], [role="dialog"], ' +
  'dialog, [data-current], [data-open], [data-own-keys]';

/** Things a Space acts on by itself. */
/** A bar of controls: the camera's toolbar, and its capsule on the scroller's playhead line. */
const BAR = '[role="toolbar"], [data-playhead-controls]';

const PRESSED_BY_SPACE = 'button, a[href], summary, [role="button"], [role="switch"], [role="tab"]';

/** True when a menu of the controls is open anywhere (one opened by the pointer keeps no focus). */
export function aMenuIsOpen(root: ParentNode = document): boolean {
  // A menu the pointer opened by resting on its button does not count: it holds no focus and
  // closes when the pointer leaves, and Space must still play or pause.
  return root.querySelector('[data-stage-menu]:not([data-hover])') !== null;
}

function elementOf(target: EventTarget | null): Element | null {
  return target instanceof Element ? target : null;
}

/** What a key press does in the view, or null when it does nothing or is not the view's. */
export function stageKeyAction(
  event: KeyEventLike,
  mode: StageMode,
  menuOpen: boolean,
): StageKeyAction | null {
  if (event.defaultPrevented || event.isComposing === true || menuOpen) return null;
  // Any modifier but Shift is a browser or system shortcut.
  if (event.ctrlKey || event.altKey || event.metaKey) return null;
  // Behind a modal dialog the view is inert.
  if (document.querySelector('[aria-modal="true"]')) return null;
  const element = elementOf(event.target);
  const own = element?.closest(OWN_KEYS) ?? null;
  // A slider (the time scale, after a tap on it) has no letter keys: I and O still begin a clip.
  const character = shortcutKey(event);
  const clipKey = character === 'i' || character === 'o';
  if (own !== null && !(clipKey && own.matches('[role="slider"]'))) return null;

  const { key, shiftKey } = event;
  const playback = mode === 'playback';
  const arrow = key === 'ArrowLeft' || key === 'ArrowRight';
  if (arrow) {
    const direction: Direction = key === 'ArrowLeft' ? 'back' : 'forward';
    // Live has nothing later: only the left arrow, a step back into Playback.
    if (!playback && direction === 'forward') return null;
    return shiftKey ? { type: 'stepMinute', direction } : { type: 'step', direction };
  }
  // Shift+D is the stats overlay. Shift belongs to the arrows; with other keys it is a different character.
  if (shiftKey) return character === 'd' ? { type: 'stats' } : null;

  if (key === ' ') {
    // A focused button or link takes the Space itself.
    if (event.repeat === true || element?.closest(PRESSED_BY_SPACE)) return null;
    return { type: 'togglePause' };
  }
  switch (character) {
    case 'l':
      return { type: 'live' };
    case ',':
      return playback ? { type: 'frame', direction: 'back' } : null;
    case '.':
      return playback ? { type: 'frame', direction: 'forward' } : null;
    case '[':
      return playback ? { type: 'speed', direction: 'back' } : null;
    case ']':
      return playback ? { type: 'speed', direction: 'forward' } : null;
    case 'n':
      return playback ? { type: 'nextRecording' } : null;
    case 'p':
      return playback ? { type: 'previousRecording' } : null;
    case 'i':
      return playback ? { type: 'clipStart' } : null;
    case 'o':
      return playback ? { type: 'clipEnd' } : null;
    default:
      return null;
  }
}

/**
 * Listens to the keys of the view while it is shown: an action the map gives is done, and the
 * key's own effect (a page scroll) is held back. `act` may return false for an action that does
 * nothing now (no next recording), which leaves the key to the browser.
 */
export function useStageKeys(
  mode: StageMode,
  act: (action: StageKeyAction) => boolean | undefined,
): void {
  const latest = useRef({ mode, act });
  useEffect(() => {
    latest.current = { mode, act };
  });
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const action = stageKeyAction(event, latest.current.mode, aMenuIsOpen());
      if (action === null) return;
      if (latest.current.act(action) === false) return;
      event.preventDefault();
    };
    // A button of the bar that a pointer clicked would keep the focus, and take the next Space
    // as its own press: Space after a click on "+10s" must play or pause, not step again. A
    // press by the keyboard (detail 0) keeps the focus, and Space stays that control's own.
    const onClick = (event: MouseEvent) => {
      if (event.detail === 0 || !(event.target instanceof Element)) return;
      if (!event.target.closest(BAR)) return;
      const held = document.activeElement;
      if (held instanceof HTMLButtonElement && held.closest(BAR)) held.blur();
    };
    document.addEventListener('keydown', onKey);
    document.addEventListener('click', onClick);
    return () => {
      document.removeEventListener('keydown', onKey);
      document.removeEventListener('click', onClick);
    };
  }, []);
}
