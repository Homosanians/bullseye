import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  ConnectionSlots,
  HIDE_DELAY_MS,
  Lingering,
  MAX_LIVE_CONNECTIONS,
  PreparedOne,
  SESSION_CHECK_INTERVAL_MS,
  SHOW_DELAY_MS,
  sharedSessionCheck,
} from './liveGrid';

test('a grid holds one prepared main stream: the tile that takes the place makes the one before let go', () => {
  const prepared = new PreparedOne();
  const gate = vi.fn();
  const yard = vi.fn();

  prepared.take(gate);
  prepared.take(gate);
  expect(gate).not.toHaveBeenCalled();
  prepared.take(yard);
  expect(gate).toHaveBeenCalledOnce();

  // Yard let its own go: the next tile has nobody to tell.
  prepared.release(yard);
  prepared.take(gate);
  expect(yard).not.toHaveBeenCalled();
});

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

test('with forty tiles the four without a place are the last four, in whatever order they asked', () => {
  const slots = new ConnectionSlots();
  const has = new Map<number, boolean>();
  // Tiles come into view as the browser reports them, which is not the order of the grid.
  const asking = Array.from({ length: 40 }, (_, index) => (index * 17) % 40);
  expect(new Set(asking).size).toBe(40);

  for (const order of asking) slots.request((granted) => has.set(order, granted), order);

  const without = [...has].filter(([, granted]) => !granted).map(([order]) => order);
  expect(without.sort((a, b) => a - b)).toEqual([36, 37, 38, 39]);
});

test('a place given back goes to the first tile in order that waits, and a tile that left is not asked', () => {
  const slots = new ConnectionSlots(2);
  const seen: string[] = [];
  const ask = (order: number) => slots.request((has) => seen.push(`${order}:${has}`), order);
  const leave2 = ask(2);
  ask(3);
  ask(1);
  // The tile that is earlier in the grid takes the place of the last one that had one.
  expect(seen).toEqual(['2:true', '3:true', '3:false', '1:true']);

  ask(0);
  expect(seen.slice(4)).toEqual(['2:false', '0:true']);
  leave2();
  ask(5);
  expect(seen.slice(6)).toEqual(['5:false']);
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

test('a zoomed tile takes one more place only if one is free, and no tile loses its place for it', () => {
  const slots = new ConnectionSlots(3);
  const seen: boolean[] = [];
  slots.request(() => undefined);
  slots.request(() => undefined);

  const give = slots.reserve();
  expect(give).not.toBeNull();
  // Every place is used now: another reservation is refused, and a new tile waits.
  expect(slots.reserve()).toBeNull();
  slots.request((has) => seen.push(has));
  expect(seen).toEqual([false]);

  // Giving the extra place back lets the waiting tile in; giving it twice changes nothing.
  give?.();
  give?.();
  expect(seen).toEqual([false, true]);
});

test('with every place used by tiles, nothing is reserved', () => {
  const slots = new ConnectionSlots(1);
  slots.request(() => undefined);
  expect(slots.reserve()).toBeNull();
});

test('a place can be asked for again in another rank without giving it up: the later ranks lose first', () => {
  const slots = new ConnectionSlots(2);
  const told: Record<string, boolean[]> = { a: [], b: [], c: [] };
  const hear = (id: string) => (granted: boolean) => told[id]?.push(granted);
  const a = slots.request(hear('a'), 0);
  slots.request(hear('b'), 1);
  slots.request(hear('c'), 2);
  // a and b hold the places; c waits.
  expect(told.a).toEqual([true]);
  expect(told.c).toEqual([false]);

  // a drops behind c (it left the view): c gets the place, a is told it lost it.
  a.reorder(10);
  expect(told.a).toEqual([true, false]);
  expect(told.b).toEqual([true]);
  expect(told.c).toEqual([false, true]);

  // And back in front: a takes the place from the last rank, with no new request.
  a.reorder(0);
  expect(told.a).toEqual([true, false, true]);
  expect(told.c).toEqual([false, true, false]);

  // A rank that changes nothing tells nobody.
  a.reorder(0);
  expect(told.a).toEqual([true, false, true]);
});
