import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ButtonPress, NUDGE_REPEAT_MS, TAP_MS, type ButtonSink } from './ptzButtons';
import type { PtzVector } from './ptzHold';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

function sink() {
  const log: string[] = [];
  const api: ButtonSink = {
    hold: vi.fn((part: Partial<PtzVector>) => {
      log.push(`hold ${JSON.stringify(part)}`);
    }),
    nudge: vi.fn((direction: PtzVector) => {
      log.push(
        `nudge ${String(direction.pan)} ${String(direction.tilt)} ${String(direction.zoom)}`,
      );
    }),
  };
  return { api, log };
}

const UP = { pan: 0, tilt: 1, zoom: 0 };
const LEFT = { pan: -1, tilt: 0, zoom: 0 };

test('a press let go before a quarter of a second is a nudge, and nothing is held', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.press();
  vi.advanceTimersByTime(TAP_MS - 1);
  press.release();
  expect(log).toEqual(['nudge 0 1 0']);
  vi.advanceTimersByTime(5000);
  expect(log).toEqual(['nudge 0 1 0']);
});

test('a press held a quarter of a second moves the camera at the speed set, and the release lets go of that axis', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.configure(0.8, true);
  press.press();
  vi.advanceTimersByTime(TAP_MS);
  expect(log).toEqual(['hold {"tilt":0.8}']);
  press.release();
  expect(log).toEqual(['hold {"tilt":0.8}', 'hold {"tilt":0}']);
});

test('a button holds only its own axis, in its own direction', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, LEFT);
  press.configure(0.5, true);
  press.press();
  vi.advanceTimersByTime(TAP_MS);
  expect(log).toEqual(['hold {"pan":-0.5}']);
});

test('a key repeating, or a second press while down, does nothing more', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.press();
  press.press();
  vi.advanceTimersByTime(TAP_MS);
  press.press();
  expect(log).toEqual(['hold {"tilt":0.5}']);
  expect(press.pressed).toBe(true);
});

test('a release with no press sends nothing', () => {
  const { api, log } = sink();
  new ButtonPress(api, UP).release();
  expect(log).toEqual([]);
});

test('a press that is lost (the window blurs) before it became a hold sends nothing, and after it lets go', () => {
  const { api, log } = sink();
  const quick = new ButtonPress(api, UP);
  quick.press();
  quick.cancel();
  vi.advanceTimersByTime(TAP_MS * 2);
  expect(log).toEqual([]);

  const held = new ButtonPress(api, UP);
  held.press();
  vi.advanceTimersByTime(TAP_MS);
  held.cancel();
  expect(log).toEqual(['hold {"tilt":0.5}', 'hold {"tilt":0}']);
  expect(held.pressed).toBe(false);
});

test('a camera that takes steps only is nudged when the hold begins and again while it goes on, and nothing is held', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.configure(0.5, false);
  press.press();
  vi.advanceTimersByTime(TAP_MS);
  expect(log).toEqual(['nudge 0 1 0']);
  vi.advanceTimersByTime(NUDGE_REPEAT_MS * 2);
  expect(log).toEqual(['nudge 0 1 0', 'nudge 0 1 0', 'nudge 0 1 0']);
  press.release();
  vi.advanceTimersByTime(NUDGE_REPEAT_MS * 3);
  expect(log).toHaveLength(3);
  expect(api.hold).not.toHaveBeenCalled();
});

test('a tap on a camera that takes steps only is the same one nudge', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.configure(0.5, false);
  press.press();
  press.release();
  expect(log).toEqual(['nudge 0 1 0']);
});

test('the zoom buttons hold the zoom axis', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, { pan: 0, tilt: 0, zoom: -1 });
  press.configure(1, true);
  press.press();
  vi.advanceTimersByTime(TAP_MS);
  expect(log).toEqual(['hold {"zoom":-1}']);
});
