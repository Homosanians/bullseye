import { afterEach, expect, test, vi } from 'vitest';
import { guardPagePinch } from './pinchGuard';

function gesture(type: string, target: EventTarget = document.body): Event {
  const event = new Event(type, { bubbles: true, cancelable: true });
  target.dispatchEvent(event);
  return event;
}

function standalone(matches: boolean) {
  vi.stubGlobal(
    'matchMedia',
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
  vi.unstubAllGlobals();
});

test('in the installed app, a pinch on the frame does not zoom the page', () => {
  standalone(true);
  stop = guardPagePinch();

  for (const type of ['gesturestart', 'gesturechange', 'gestureend']) {
    expect(gesture(type).defaultPrevented, type).toBe(true);
  }
});

test('the guard only cancels the page zoom: the gesture still reaches every other listener', () => {
  standalone(true);
  // A picture that zooms by itself, and does not cancel anything (the guard must).
  const picture = document.createElement('div');
  document.body.append(picture);
  const seen: string[] = [];
  picture.addEventListener('gesturechange', () => {
    seen.push('picture');
  });
  stop = guardPagePinch();
  // Added after the guard, on the same document: it still hears the gesture.
  const later = () => {
    seen.push('document');
  };
  document.addEventListener('gesturechange', later);

  const event = gesture('gesturechange', picture);

  expect(event.defaultPrevented).toBe(true);
  expect(seen).toEqual(['picture', 'document']);
  document.removeEventListener('gesturechange', later);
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
