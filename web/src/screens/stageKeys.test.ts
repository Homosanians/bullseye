import { renderHook } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import {
  aMenuIsOpen,
  stageKeyAction,
  useStageKeys,
  type KeyEventLike,
  type StageKeyAction,
} from './stageKeys';

/** The physical key a Latin character comes from on a US layout, as `event.code` names it. */
const CODES: Record<string, string> = {
  ' ': 'Space',
  ',': 'Comma',
  '<': 'Comma',
  '.': 'Period',
  '[': 'BracketLeft',
  ']': 'BracketRight',
};
function codeFor(key: string): string {
  if (/^[a-z]$/i.test(key)) return `Key${key.toUpperCase()}`;
  return CODES[key] ?? key;
}

function press(
  key: string,
  extra: Partial<KeyEventLike> = {},
  target: EventTarget | null = document.body,
) {
  return {
    key,
    code: codeFor(key),
    shiftKey: false,
    ctrlKey: false,
    altKey: false,
    metaKey: false,
    defaultPrevented: false,
    target,
    ...extra,
  } satisfies KeyEventLike;
}

const element = (html: string): HTMLElement => {
  document.body.insertAdjacentHTML('beforeend', html);
  return document.body.lastElementChild as HTMLElement;
};

afterEach(() => {
  document.body.innerHTML = '';
});

const playback = (event: KeyEventLike, menu = false) => stageKeyAction(event, 'playback', menu);
const live = (event: KeyEventLike, menu = false) => stageKeyAction(event, 'live', menu);

test('in Playback every key of the map does what the spec says', () => {
  const expected: [string, Partial<KeyEventLike>, StageKeyAction][] = [
    [' ', {}, { type: 'togglePause' }],
    ['ArrowLeft', {}, { type: 'step', direction: 'back' }],
    ['ArrowRight', {}, { type: 'step', direction: 'forward' }],
    ['ArrowLeft', { shiftKey: true }, { type: 'stepMinute', direction: 'back' }],
    ['ArrowRight', { shiftKey: true }, { type: 'stepMinute', direction: 'forward' }],
    [',', {}, { type: 'frame', direction: 'back' }],
    ['.', {}, { type: 'frame', direction: 'forward' }],
    ['[', {}, { type: 'speed', direction: 'back' }],
    [']', {}, { type: 'speed', direction: 'forward' }],
    ['l', {}, { type: 'live' }],
    ['L', {}, { type: 'live' }],
    ['n', {}, { type: 'nextRecording' }],
    ['p', {}, { type: 'previousRecording' }],
    ['i', {}, { type: 'clipStart' }],
    ['I', {}, { type: 'clipStart' }],
    ['o', {}, { type: 'clipEnd' }],
    ['O', {}, { type: 'clipEnd' }],
  ];
  for (const [key, extra, action] of expected) {
    expect(playback(press(key, extra)), key).toEqual(action);
  }
});

test('in Live only Space, L and the left arrow (a step back into Playback) act', () => {
  expect(live(press(' '))).toEqual({ type: 'togglePause' });
  expect(live(press('l'))).toEqual({ type: 'live' });
  expect(live(press('ArrowLeft'))).toEqual({ type: 'step', direction: 'back' });
  expect(live(press('ArrowLeft', { shiftKey: true }))).toEqual({
    type: 'stepMinute',
    direction: 'back',
  });
  for (const key of ['ArrowRight', ',', '.', '[', ']', 'n', 'p', 'i', 'o']) {
    expect(live(press(key)), key).toBeNull();
  }
  expect(live(press('ArrowRight', { shiftKey: true }))).toBeNull();
});

test('any modifier but Shift leaves a key to the browser', () => {
  for (const modifier of ['ctrlKey', 'altKey', 'metaKey'] as const) {
    expect(playback(press('ArrowLeft', { [modifier]: true }))).toBeNull();
    expect(playback(press(' ', { [modifier]: true }))).toBeNull();
    expect(playback(press('l', { [modifier]: true }))).toBeNull();
  }
  // Shift with a letter or a comma is another character.
  expect(playback(press('L', { shiftKey: true }))).toBeNull();
  expect(playback(press('<', { shiftKey: true }))).toBeNull();
});

test('a key already handled, or typed into an input method, is left alone', () => {
  expect(playback(press(' ', { defaultPrevented: true }))).toBeNull();
  expect(playback(press('ArrowLeft', { isComposing: true }))).toBeNull();
});

test('a text field keeps its keys', () => {
  for (const html of [
    '<input type="text">',
    '<textarea></textarea>',
    '<select><option>a</option></select>',
    '<div contenteditable="true">x</div>',
    '<div role="textbox">x</div>',
  ]) {
    const target = element(html);
    for (const key of [' ', 'ArrowLeft', ',', 'l', 'n']) {
      expect(playback(press(key, {}, target)), `${html} ${key}`).toBeNull();
    }
  }
});

test('I and O begin a clip from the scroller’s slider, which has no letter keys; a field keeps them', () => {
  const slider = element('<div role="slider" tabindex="0">time</div>');
  expect(playback(press('i', {}, slider))).toEqual({ type: 'clipStart' });
  expect(playback(press('o', {}, slider))).toEqual({ type: 'clipEnd' });
  expect(playback(press('i', {}, element('<input type="text">')))).toBeNull();
  expect(
    playback(press('o', {}, element('<section role="dialog"><button>ok</button></section>'))),
  ).toBeNull();
});

test('the scroller’s slider keeps its arrows, and so do menus, radio groups, lists and dialogs', () => {
  for (const html of [
    '<div role="slider" tabindex="0">time</div>',
    '<ul role="menu"><li role="menuitemradio">1x</li></ul>',
    '<div role="radiogroup"><button role="radio">LQ</button></div>',
    '<div role="listbox"><div role="option">a</div></div>',
    '<button role="combobox">a</button>',
    '<section role="dialog"><button>ok</button></section>',
    '<button data-current="gate">Gate</button>',
  ]) {
    const holder = element(`<div>${html}</div>`);
    const inner = holder.firstElementChild?.firstElementChild ?? holder.firstElementChild;
    for (const key of ['ArrowLeft', 'ArrowRight', ',', ']']) {
      expect(playback(press(key, {}, inner)), `${html} ${key}`).toBeNull();
    }
  }
});

test('a menu open anywhere in the controls stops every key', () => {
  expect(playback(press('ArrowLeft'), true)).toBeNull();
  expect(live(press(' '), true)).toBeNull();
  expect(aMenuIsOpen()).toBe(false);
  element('<ul role="menu" data-stage-menu></ul>');
  expect(aMenuIsOpen()).toBe(true);
});

test('Space on a focused button or link is that control’s own press, and a held Space does not repeat', () => {
  const button = element('<button>Back 10 seconds</button>');
  const link = element('<a href="#/x">x</a>');
  expect(playback(press(' ', {}, button))).toBeNull();
  expect(playback(press(' ', {}, link))).toBeNull();
  // The arrows and letters still work from a button: the bar is not a widget with arrows.
  expect(playback(press('ArrowLeft', {}, button))).toEqual({ type: 'step', direction: 'back' });
  expect(playback(press(' ', { repeat: true }))).toBeNull();
});

test('behind a modal dialog every key is left alone', () => {
  element('<div aria-modal="true"></div>');
  expect(playback(press('ArrowLeft'))).toBeNull();
  expect(live(press(' '))).toBeNull();
});

test('a menu opened by hover does not count as open; one opened any other way does', () => {
  element('<ul role="menu" data-stage-menu data-hover></ul>');
  expect(aMenuIsOpen()).toBe(false);
  element('<ul role="menu" data-stage-menu></ul>');
  expect(aMenuIsOpen()).toBe(true);
});

test('Shift+D is the stats overlay in both modes, and no other modifier makes it so', () => {
  expect(live(press('D', { shiftKey: true }))).toEqual({ type: 'stats' });
  expect(playback(press('d', { shiftKey: true }))).toEqual({ type: 'stats' });
  expect(live(press('d'))).toBeNull();
  expect(live(press('D', { shiftKey: true, ctrlKey: true }))).toBeNull();
  expect(live(press('D', { shiftKey: true }), true)).toBeNull();
  expect(live(press('D', { shiftKey: true }, element('<input type="text">')))).toBeNull();
});

/** The keys of the map on the Russian layout: the character it types, and the key's place. */
const RUSSIAN: [string, string, Partial<KeyEventLike>, StageKeyAction][] = [
  ['д', 'KeyL', {}, { type: 'live' }],
  ['б', 'Comma', {}, { type: 'frame', direction: 'back' }],
  ['ю', 'Period', {}, { type: 'frame', direction: 'forward' }],
  ['х', 'BracketLeft', {}, { type: 'speed', direction: 'back' }],
  ['ъ', 'BracketRight', {}, { type: 'speed', direction: 'forward' }],
  ['т', 'KeyN', {}, { type: 'nextRecording' }],
  ['з', 'KeyP', {}, { type: 'previousRecording' }],
  ['ш', 'KeyI', {}, { type: 'clipStart' }],
  ['щ', 'KeyO', {}, { type: 'clipEnd' }],
  ['В', 'KeyD', { shiftKey: true }, { type: 'stats' }],
];

test('the keys match by their place, so they work on the Russian layout too', () => {
  for (const [key, code, extra, action] of RUSSIAN) {
    expect(playback(press(key, { code, ...extra })), `${key} ${code}`).toEqual(action);
  }
  expect(live(press('д', { code: 'KeyL' }))).toEqual({ type: 'live' });
});

test('a Latin layout goes by the keycap: a French "," on the M key steps a frame, its ";" does not', () => {
  expect(playback(press(',', { code: 'KeyM' }))).toEqual({ type: 'frame', direction: 'back' });
  expect(playback(press(';', { code: 'Comma' }))).toBeNull();
  // Dvorak: "l" is on the P key.
  expect(playback(press('l', { code: 'KeyP' }))).toEqual({ type: 'live' });
});

test('a keydown on the Russian layout does the action of its key, and a field still keeps it', () => {
  const act = vi.fn<(action: StageKeyAction) => boolean | undefined>(() => true);
  const { unmount } = renderHook(() => {
    useStageKeys('playback', act);
  });
  for (const [key, code, extra, action] of RUSSIAN) {
    act.mockClear();
    const event = new KeyboardEvent('keydown', {
      key,
      code,
      bubbles: true,
      cancelable: true,
      ...extra,
    });
    document.body.dispatchEvent(event);
    expect(act, `${key} ${code}`).toHaveBeenCalledWith(action);
    expect(event.defaultPrevented).toBe(true);
  }
  act.mockClear();
  element('<input type="text">').dispatchEvent(
    new KeyboardEvent('keydown', { key: 'д', code: 'KeyL', bubbles: true }),
  );
  expect(act).not.toHaveBeenCalled();
  unmount();
});

test('I and O on the Russian layout still begin a clip from the scroller’s slider', () => {
  const slider = element('<div role="slider" tabindex="0">time</div>');
  expect(playback(press('ш', { code: 'KeyI' }, slider))).toEqual({ type: 'clipStart' });
  expect(playback(press('щ', { code: 'KeyO' }, slider))).toEqual({ type: 'clipEnd' });
});
