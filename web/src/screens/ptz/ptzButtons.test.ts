import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ButtonPress, NUDGE_REPEAT_MS, type ButtonSink } from './ptzButtons';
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
    hold: vi.fn((part: Partial<PtzVector>, options?: { now?: boolean }) => {
      log.push(`hold ${JSON.stringify(part)}${options?.now === true ? ' now' : ''}`);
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

test('a press moves the camera the moment it goes down, at the speed set, with no wait to tell a tap from a hold', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.configure(0.8, true);
  press.press();
  expect(log).toEqual(['hold {"tilt":0.8}']);
});

test('the release lets go of the axis and sends nothing else, however short the press', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.press();
  press.release();
  expect(log).toEqual(['hold {"tilt":0.5}', 'hold {"tilt":0}']);
  vi.advanceTimersByTime(5000);
  expect(log).toEqual(['hold {"tilt":0.5}', 'hold {"tilt":0}']);
  expect(api.nudge).not.toHaveBeenCalled();
});

test('a press held for ten seconds sends nothing between the press and the release', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, LEFT);
  press.press();
  vi.advanceTimersByTime(10_000);
  expect(log).toEqual(['hold {"pan":-0.5}']);
  press.release();
  expect(log).toEqual(['hold {"pan":-0.5}', 'hold {"pan":0}']);
});

test('a button holds only its own axis, in its own direction', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, LEFT);
  press.configure(0.5, true);
  press.press();
  expect(log).toEqual(['hold {"pan":-0.5}']);
});

test('a key repeating, or a second press while down, does nothing more', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.press();
  press.press();
  vi.advanceTimersByTime(1000);
  press.press();
  expect(log).toEqual(['hold {"tilt":0.5}']);
  expect(press.pressed).toBe(true);
});

test('a release with no press sends nothing', () => {
  const { api, log } = sink();
  new ButtonPress(api, UP).release();
  expect(log).toEqual([]);
});

test('a press that is lost (the pointer cancelled, the window blurred) stops at once', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.press();
  press.cancel();
  expect(log).toEqual(['hold {"tilt":0.5}', 'hold {"tilt":0} now']);
  expect(press.pressed).toBe(false);
  press.release();
  expect(log).toHaveLength(2);
});

test('a camera that takes steps only is nudged when the press goes down and again while it is held, and nothing is held', () => {
  const { api, log } = sink();
  const press = new ButtonPress(api, UP);
  press.configure(0.5, false);
  press.press();
  expect(log).toEqual(['nudge 0 1 0']);
  vi.advanceTimersByTime(NUDGE_REPEAT_MS * 2);
  expect(log).toEqual(['nudge 0 1 0', 'nudge 0 1 0', 'nudge 0 1 0']);
  press.release();
  vi.advanceTimersByTime(NUDGE_REPEAT_MS * 3);
  expect(log).toHaveLength(3);
  expect(api.hold).not.toHaveBeenCalled();
});

test('a tap on a camera that takes steps only is the one nudge of its press, and the release sends nothing', () => {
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
  expect(log).toEqual(['hold {"zoom":-1}']);
});
