import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { MeContext } from '../api/permissions';
import type { EventKind, Me } from '../api/types';
import { KINDS_REFETCH_MS, drawsMark, useEventKinds } from './useKindClasses';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

const MOTION: EventKind = { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' };
const NEW: EventKind = {
  source: 'onvif_profile_t',
  kind: 'vendor.RuleEngine/Loitering',
  class: 'alarm',
};

const userOf = (id: string, isAdmin: boolean): Me =>
  ({ id, name: id, email: null, level: 'full', permissions: [], isAdmin }) as unknown as Me;

/** A client whose `events/kinds` gives the answers in turn, each when `release` is called (or at once). */
function apiAnswering(answers: EventKind[][], held = false) {
  let call = 0;
  const waiting: (() => void)[] = [];
  const listEventKinds = vi.fn(() => {
    const answer = answers[Math.min(call++, answers.length - 1)] ?? [];
    if (!held) return Promise.resolve(answer);
    return new Promise<EventKind[]>((resolve) => {
      waiting.push(() => {
        resolve(answer);
      });
    });
  });
  const api = { listEventKinds } as unknown as ApiClient;
  const release = async () => {
    await act(async () => {
      waiting.shift()?.();
      await Promise.resolve();
    });
  };
  return { api, listEventKinds, release };
}

const settle = () =>
  act(async () => {
    await Promise.resolve();
  });
const after = (ms: number) =>
  act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });

function render(api: ApiClient, me: Me | null = userOf('admin', true)) {
  let user = me;
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <MeContext value={user}>{children}</MeContext>
    </ApiContext>
  );
  const view = renderHook(() => useEventKinds(), { wrapper });
  return {
    ...view,
    signInAs: (next: Me | null) => {
      user = next;
      view.rerender();
    },
  };
}

test('a kind met without a class asks for the kinds again, once and a moment later', async () => {
  const { api, listEventKinds } = apiAnswering([[MOTION], [MOTION, NEW]]);
  const { result } = render(api);
  await settle();
  expect(result.current.settled).toBe(true);
  expect(listEventKinds).toHaveBeenCalledTimes(1);

  // A known kind asks nothing; an unknown one, met twice, asks once, after the wait.
  result.current.note('onvif_profile_t', 'motion');
  result.current.note(NEW.source, NEW.kind);
  result.current.note(NEW.source, NEW.kind);
  await after(KINDS_REFETCH_MS - 1);
  expect(listEventKinds).toHaveBeenCalledTimes(1);
  await after(1);
  expect(listEventKinds).toHaveBeenCalledTimes(2);
  expect(result.current.classes.get(`${NEW.source}.${NEW.kind}`)).toBe('alarm');

  // Still unknown after its one ask: not asked about again.
  result.current.note('onvif_profile_t', 'vendor.Never/Listed');
  await after(KINDS_REFETCH_MS);
  expect(listEventKinds).toHaveBeenCalledTimes(3);
  result.current.note('onvif_profile_t', 'vendor.Never/Listed');
  await after(KINDS_REFETCH_MS * 3);
  expect(listEventKinds).toHaveBeenCalledTimes(3);
});

test('a kind noted while an answer is on its way is asked about when that answer lands', async () => {
  const { api, listEventKinds, release } = apiAnswering([[MOTION], [MOTION], [MOTION, NEW]], true);
  const { result } = render(api);
  await release();
  // The first refetch is under way when the second kind is noted.
  result.current.note('onvif_profile_t', 'vendor.First/One');
  await after(KINDS_REFETCH_MS);
  expect(listEventKinds).toHaveBeenCalledTimes(2);
  result.current.note(NEW.source, NEW.kind);
  await after(KINDS_REFETCH_MS);
  expect(listEventKinds).toHaveBeenCalledTimes(2);
  await release();
  expect(listEventKinds).toHaveBeenCalledTimes(3);
  await release();
  expect(result.current.classes.get(`${NEW.source}.${NEW.kind}`)).toBe('alarm');
});

test('screens that need the kinds together ask once', async () => {
  const { api, listEventKinds } = apiAnswering([[MOTION]]);
  render(api);
  render(api);
  render(api);
  await settle();
  expect(listEventKinds).toHaveBeenCalledTimes(1);
});

test('another user signing in on the same page asks afresh and never sees the kinds before', async () => {
  const VIEWER_KIND: EventKind = { source: 'onvif_profile_t', kind: 'tamper', class: 'alarm' };
  const { api, listEventKinds } = apiAnswering([[MOTION, NEW], [VIEWER_KIND]]);
  const { result, signInAs } = render(api, userOf('admin', true));
  // The screens stay mounted while the session changes under them (no reload).
  await settle();
  expect(result.current.kinds).toEqual([MOTION, NEW]);

  signInAs(userOf('viewer', false));
  await settle();
  expect(listEventKinds).toHaveBeenCalledTimes(2);
  expect(result.current.kinds).toEqual([VIEWER_KIND]);
});

test('a screen that draws no marks asks for nothing', () => {
  const { api, listEventKinds } = apiAnswering([[MOTION]]);
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  renderHook(() => useEventKinds(false), { wrapper });
  expect(listEventKinds).not.toHaveBeenCalled();
});

test('the timeline draws the camera alarms only: never a server event or a status report', () => {
  const classes = new Map([
    ['onvif_profile_t.motion', 'alarm' as const],
    ['onvif_profile_t.vendor.Monitoring/ProcessorUsage', 'status' as const],
    ['system.camera_offline', 'status' as const],
  ]);
  expect(drawsMark(classes, { source: 'onvif_profile_t', kind: 'motion' })).toBe(true);
  expect(
    drawsMark(classes, { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage' }),
  ).toBe(false);
  for (const kind of ['camera_offline', 'storage_problem', 'recorder_unreachable']) {
    expect(drawsMark(classes, { source: 'system', kind })).toBe(false);
  }
});
