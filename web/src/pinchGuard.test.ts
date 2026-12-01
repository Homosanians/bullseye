import { afterEach, expect, test, vi } from 'vitest';
import { guardPagePinch } from './pinchGuard';

function gesture(type: string, target: EventTarget = document.body): Event {
  const event = new Event(type, { bubbles: true, cancelable: true });
  target.dispatchEvent(event);
  return event;
}

function standalone(matches: boolean) {
  vi.spyOn(window, 'matchMedia').mockImplementation(
    (query: string) =>
      ({
        matches: matches && query === '(display-mode: standalone)',
        media: query,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
      }) as unknown as MediaQueryList,
  );
}

let stop: (() => void) | undefined;

afterEach(() => {
  stop?.();
  stop = undefined;
  vi.restoreAllMocks();
});

test('in the installed app, a pinch on the frame does not zoom the page', () => {
  standalone(true);
  stop = guardPagePinch();

  for (const type of ['gesturestart', 'gesturechange', 'gestureend']) {
    expect(gesture(type).defaultPrevented, type).toBe(true);
  }
});

test('a zoom of its own still gets the pinch first: the picture zooms, the page does not', () => {
  standalone(true);
  stop = guardPagePinch();
  const picture = document.createElement('div');
  document.body.append(picture);
  const scales: number[] = [];
  picture.addEventListener('gesturechange', (event) => {
    scales.push(1);
    event.preventDefault();
  });

  expect(gesture('gesturechange', picture).defaultPrevented).toBe(true);
  expect(scales).toEqual([1]);
  picture.remove();
});

test('in a browser tab the page still zooms: the visitor may need it', () => {
  standalone(false);
  stop = guardPagePinch();

  expect(gesture('gesturestart').defaultPrevented).toBe(false);
});

test('stopping the guard lets the pinch through again', () => {
  standalone(true);
  guardPagePinch()();

  expect(gesture('gesturestart').defaultPrevented).toBe(false);
});
