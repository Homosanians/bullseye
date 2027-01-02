import { expect, test } from 'vitest';
import { answered, forgotten, messageOf, sent, type Attempt, type End } from './ownPassword';

/*
 * Every order of up to three attempts is walked, with opening the form, closing it, dismissing and
 * answers in between. What may be said is judged by what happened alone, not by how the list is kept.
 */

const ATTEMPTS = 3;

/** What happened to one attempt. */
interface Told {
  end: End | 'open';
  /** Its answer was shown in the dialog it was sent from. */
  inDialog: boolean;
  /** Sent before a success was said: its refusal says nothing about the password any more. */
  beforeSaid: boolean;
  /** What it came to was on the page, or needed no saying. */
  said: boolean;
}

interface State {
  list: readonly Attempt[];
  open: boolean;
  /** The attempt the open form waits for. */
  waiting: number | null;
  happened: readonly Told[];
  trail: readonly string[];
}

const reasonOf = (attempt: number) => `reason ${String(attempt)}`;
const message = (state: State) => messageOf(state.list, state.open);

/** What the page says now has been said: a success settles all that was sent before it. */
function seen(state: State): State {
  const now = message(state);
  if (now === null) return state;
  return {
    ...state,
    happened: state.happened.map((one) =>
      now.kind === 'changed'
        ? { ...one, beforeSaid: true, said: one.end !== 'open' }
        : { ...one, said: one.said || one.end !== 'open' },
    ),
  };
}

function steps(state: State): State[] {
  const next: State[] = [];
  const add = (what: string, change: Partial<State>) => {
    next.push({ ...state, ...change, trail: [...state.trail, what] });
  };
  if (state.open) {
    add('close', { open: false, waiting: null });
    if (state.waiting === null && state.happened.length < ATTEMPTS) {
      const id = state.happened.length + 1;
      add(`send ${String(id)}`, {
        list: sent(state.list, id),
        waiting: id,
        happened: [
          ...state.happened,
          { end: 'open', inDialog: false, beforeSaid: false, said: false },
        ],
      });
    }
  } else {
    add('open', { open: true, list: forgotten(state.list) });
    if (message(state) !== null) add('dismiss', { list: forgotten(state.list) });
  }
  state.happened.forEach((one, index) => {
    if (one.end !== 'open') return;
    const id = index + 1;
    const inDialog = state.waiting === id;
    for (const end of ['changed', 'refused', 'unknown'] as const) {
      const closes = inDialog && end === 'changed';
      add(`${end} ${String(id)}`, {
        list: answered(
          state.list,
          id,
          end === 'refused' ? { kind: 'notChanged', reason: reasonOf(id) } : { kind: end },
          inDialog,
        ),
        waiting: inDialog ? null : state.waiting,
        open: closes ? false : state.open,
        happened: state.happened.map((other, at) => {
          const mine = at === index ? { ...other, end, inDialog } : other;
          // Said by the dialog, which closes with it.
          if (closes) return { ...mine, beforeSaid: true, said: mine.end !== 'open' };
          return at === index && inDialog && end === 'refused' ? { ...mine, said: true } : mine;
        }),
      });
    }
  });
  return next;
}

function check(before: State | null, state: State) {
  const now = message(state);
  const why = state.trail.join(', ');
  const all = state.happened;
  const unsaidSuccess = all.some((one) => one.end === 'changed' && !one.said);

  if (state.open) expect(now, why).toBeNull();
  // 1. A success is said before anything else, and a refusal never takes it away.
  if (!state.open && unsaidSuccess) expect(now?.kind, why).toBe('changed');
  if (before !== null && message(before)?.kind === 'changed' && !state.open) {
    if (!/^(dismiss|open)/.test(state.trail.at(-1) ?? '')) expect(now?.kind, why).toBe('changed');
  }
  if (now?.kind === 'notChanged') {
    expect(unsaidSuccess, why).toBe(false);
    // 1. After a success only an attempt sent since it was said can be refused.
    const refused = all.filter((one) => one.end === 'refused' && !one.beforeSaid && !one.inDialog);
    expect(refused.length, why).toBeGreaterThan(0);
    // 2. Nothing is on its way, and no end is unknown, unless a success has been said since.
    expect(
      all.filter((one) => one.end === 'open'),
      why,
    ).toEqual([]);
    expect(
      all.filter((one) => one.end === 'unknown' && !one.beforeSaid),
      why,
    ).toEqual([]);
    // 3. Not the answer a dialog gave.
    const from = all.find((_, index) => reasonOf(index + 1) === now.reason);
    expect(from?.inDialog, why).toBe(false);
  }
  if (!state.open && !unsaidSuccess) {
    const unsaid = all.filter((one) => one.end !== 'open' && !one.said && !one.beforeSaid);
    // 2. An unknown end is said; 3. and with nothing unsaid the page is silent.
    if (unsaid.some((one) => one.end === 'unknown')) expect(now?.kind, why).toBe('unknown');
    if (unsaid.length > 0) expect(now, why).not.toBeNull();
  }
}

test('in every order of up to three attempts the page says nothing untrue, and leaves nothing unsaid', () => {
  const start: State = { list: [], open: false, waiting: null, happened: [], trail: [] };
  const known = new Set<string>();
  const queue: State[] = [start];
  for (let state = queue.pop(); state !== undefined; state = queue.pop()) {
    for (const next of steps(state)) {
      // What was on the page until now has been seen, whatever comes next.
      const was = seen(state);
      const happened = next.happened.map((one, index) => ({
        ...one,
        beforeSaid: one.beforeSaid || was.happened[index]?.beforeSaid === true,
        said: one.said || was.happened[index]?.said === true,
      }));
      const now = { ...next, happened };
      check(state, now);
      const key = JSON.stringify([now.list, now.open, now.waiting, now.happened]);
      if (known.has(key)) continue;
      known.add(key);
      queue.push(now);
    }
  }
  expect(known.size).toBeGreaterThan(1000);
});

test('the reason said is the newest refusal’s', () => {
  const refused = (reason: string) => ({ kind: 'notChanged', reason }) as const;
  let list = sent(sent([], 1), 2);
  list = answered(list, 2, refused('newer'), false);
  // The first may still go through.
  expect(messageOf(list, false)).toEqual({ kind: 'unknown' });
  list = answered(list, 1, refused('older'), false);
  expect(messageOf(list, false)).toEqual(refused('newer'));
});
