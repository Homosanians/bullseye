import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { useFullscreen } from './useFullscreen';

/*
 * An iPhone (mocked): no full screen for an element, only a video's own. The button is there from
 * the first render, a press asks the shown video, and a refusal breaks nothing.
 */

const prototype = HTMLVideoElement.prototype as HTMLVideoElement & {
  webkitEnterFullscreen?: () => void;
};

let figure: HTMLElement;

beforeEach(() => {
  Object.defineProperty(document, 'fullscreenEnabled', { value: false, configurable: true });
  figure = document.createElement('figure');
  const front = document.createElement('video');
  front.setAttribute('data-front', '');
  figure.append(document.createElement('video'), front);
  document.body.append(figure);
});

afterEach(() => {
  delete prototype.webkitEnterFullscreen;
  figure.remove();
  Reflect.deleteProperty(document, 'fullscreenEnabled');
});

test('an iPhone has the button from the first render, and a press asks the video in front', () => {
  const enter = vi.fn(function (this: HTMLVideoElement) {
    expect(this.hasAttribute('data-front')).toBe(true);
  });
  prototype.webkitEnterFullscreen = enter;
  const ref = { current: null as HTMLElement | null };
  const seen: boolean[] = [];
  const { result } = renderHook(() => {
    const control = useFullscreen(ref);
    seen.push(control.supported);
    return control;
  });
  expect(seen[0]).toBe(true);
  ref.current = figure;
  act(() => {
    result.current.toggle();
  });
  expect(enter).toHaveBeenCalledTimes(1);
});

test('a video that refuses (no picture yet) throws nothing out of the press', () => {
  prototype.webkitEnterFullscreen = () => {
    throw new DOMException('not yet', 'InvalidStateError');
  };
  const ref = { current: figure };
  const { result } = renderHook(() => useFullscreen(ref));
  expect(() => {
    result.current.toggle();
  }).not.toThrow();
});

test('a browser with neither has no button', () => {
  const { result } = renderHook(() => useFullscreen({ current: figure }));
  expect(result.current.supported).toBe(false);
});
