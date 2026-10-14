import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  ConnectionSlots,
  HIDE_DELAY_MS,
  Lingering,
  MAX_LIVE_CONNECTIONS,
  SESSION_CHECK_INTERVAL_MS,
  SHOW_DELAY_MS,
  sharedSessionCheck,
} from './liveGrid';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

// ---------- Places ----------

test('a page plays a stated number of cameras at once', () => {
  expect(MAX_LIVE_CONNECTIONS).toBe(36);
});

test('places are given while there are any, and whoever comes after waits in line', () => {
  const slots = new ConnectionSlots(2);
  const granted: Record<string, boolean[]> = { a: [], b: [], c: [], d: [] };
  const ask = (name: string) => slots.request((has) => granted[name]?.push(has));

  const leaveA = ask('a');
  ask('b');
  ask('c');
  ask('d');
  expect(granted).toEqual({ a: [true], b: [true], c: [false], d: [false] });

  // A place that is given back goes to the one who waited longest.
  leaveA();
  expect(granted).toEqual({ a: [true], b: [true], c: [false, true], d: [false] });
});

test('giving a place back twice, or leaving the line, frees nothing that is not there', () => {
  const slots = new ConnectionSlots(1);
  const seen: string[] = [];
  const leaveA = slots.request((has) => seen.push(`a:${has}`));
  const leaveB = slots.request((has) => seen.push(`b:${has}`));
  const leaveC = slots.request((has) => seen.push(`c:${has}`));

  leaveB();
  leaveA();
  leaveA();
  leaveC();
  slots.request((has) => seen.push(`d:${has}`));
  slots.request((has) => seen.push(`e:${has}`));

  expect(seen).toEqual(['a:true', 'b:false', 'c:false', 'c:true', 'd:true', 'e:false']);
});

// ---------- On screen ----------

test('a tile that comes into view connects after a short wait, and one scrolled past never does', () => {
  const changes: boolean[] = [];
  const tile = new Lingering((active) => changes.push(active));

  tile.set(true);
  vi.advanceTimersByTime(SHOW_DELAY_MS - 1);
  expect(changes).toEqual([]);
  vi.advanceTimersByTime(1);
  expect(changes).toEqual([true]);

  const passed = new Lingering((active) => changes.push(active));
  passed.set(true);
  vi.advanceTimersByTime(SHOW_DELAY_MS - 1);
  passed.set(false);
  vi.advanceTimersByTime(60_000);
  expect(changes).toEqual([true]);
});

test('a tile that leaves the view keeps its connection for two seconds, in case it comes back', () => {
  const changes: boolean[] = [];
  const tile = new Lingering((active) => changes.push(active));
  tile.set(true);
  vi.advanceTimersByTime(SHOW_DELAY_MS);

  tile.set(false);
  vi.advanceTimersByTime(HIDE_DELAY_MS - 1);
  tile.set(true);
  vi.advanceTimersByTime(60_000);
  expect(changes).toEqual([true]);

  tile.set(false);
  vi.advanceTimersByTime(HIDE_DELAY_MS - 1);
  expect(changes).toEqual([true]);
  vi.advanceTimersByTime(1);
  expect(changes).toEqual([true, false]);
  expect(HIDE_DELAY_MS).toBe(2000);
});

test('a tile that is gone changes nothing any more', () => {
  const changes: boolean[] = [];
  const tile = new Lingering((active) => changes.push(active));

  tile.set(true);
  tile.dispose();
  vi.advanceTimersByTime(60_000);
  tile.set(true);
  vi.advanceTimersByTime(60_000);

  expect(changes).toEqual([]);
  expect(vi.getTimerCount()).toBe(0);
});

// ---------- The session question ----------

test('many tiles asking about the session at once make one request', async () => {
  let asked = 0;
  let answer: (signedIn: boolean) => void = () => undefined;
  const check = sharedSessionCheck(() => {
    asked += 1;
    return new Promise<boolean>((resolve) => {
      answer = resolve;
    });
  });

  const answers = [check(), check(), check()];
  answer(false);

  expect(await Promise.all(answers)).toEqual([false, false, false]);
  expect(asked).toBe(1);
});

test('the answer is good for a few seconds, and a question that failed is asked again', async () => {
  const replies: (() => Promise<boolean>)[] = [
    () => Promise.reject(new Error('down')),
    () => Promise.resolve(true),
    () => Promise.resolve(false),
  ];
  const ask = vi.fn(() => (replies.shift() ?? (() => Promise.resolve(false)))());
  const check = sharedSessionCheck(ask);

  await expect(check()).rejects.toThrow('down');
  expect(await check()).toBe(true);
  vi.advanceTimersByTime(SESSION_CHECK_INTERVAL_MS - 1);
  expect(await check()).toBe(true);
  expect(ask).toHaveBeenCalledTimes(2);

  vi.advanceTimersByTime(1);
  expect(await check()).toBe(false);
  expect(ask).toHaveBeenCalledTimes(3);
});
