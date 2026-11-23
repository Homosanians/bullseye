import { act, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import { useRef, type ReactNode } from 'react';
import { expect, test, vi } from 'vitest';
import { ApiContext } from '../../api/context';
import { MeContext } from '../../api/permissions';
import { clientWithAnswers } from '../../api/testClient';
import { PERMISSIONS, type Device, type Me } from '../../api/types';
import { ADMIN_ME } from '../../test/asAdmin';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeCell, type PlaybackView } from '../playback';
import { ClipBar } from '../timeline/ClipBar';
import type { RangeSession } from '../timeline/useRangeSelect';
import { ZoneClock } from '../zoneClock';
import { ReplayEntryContext, eventSpan, type ReplayEntry } from './replayEntry';
import { useLiveReplay } from './useLiveReplay';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const clock = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });

/** A viewer who may watch and play back every camera, but is no administrator. */
const VIEWER: Me = { ...ADMIN_ME, isAdmin: false, permissions: [...PERMISSIONS] };

const GATE = { id: 'gate', name: 'Gate', streams: [] } as unknown as Device;
const PLAYBACK = { role: 'sub', time: new TimeCell(), seek: vi.fn() } as unknown as PlaybackView;

function entryFor(me: Me, playing: boolean, device: Device | null = GATE) {
  const { api } = clientWithAnswers({ 'GET settings': { values: [], revision: 1 } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <MeContext value={me}>{children}</MeContext>
    </ApiContext>
  );
  return renderHook(
    () => {
      const page = useRef<HTMLDivElement>(null);
      return useLiveReplay({
        device,
        playing,
        playback: PLAYBACK,
        clock,
        page,
        settingsOpen: false,
        closeSettings: () => undefined,
      }).entry;
    },
    { wrapper },
  ).result.current;
}

function session(seconds: number): RangeSession {
  return {
    range: { startMs: T0, endMs: T0 + seconds * 1000 },
    note: null,
    enter: vi.fn(),
    change: vi.fn(),
    startHere: vi.fn(),
    endHere: vi.fn(),
    cancel: vi.fn(),
    done: vi.fn(),
    asking: false,
    ask: vi.fn(),
    stopAsking: vi.fn(),
  };
}

function clipBar(seconds: number, entry: ReplayEntry | null, cameraId = 'gate') {
  const { api } = clientWithAnswers({});
  render(
    <ApiContext value={api}>
      <ReplayEntryContext value={entry}>
        <ClipBar
          session={session(seconds)}
          clock={clock}
          cameraId={cameraId}
          cameraName="Gate"
          stream="sub"
          playheadMs={() => T0}
          onAdded={() => undefined}
        />
      </ReplayEntryContext>
    </ApiContext>,
  );
}

test('the replay action shows only to admins with recording on one camera', () => {
  // The view offers it to an administrator in Playback of the camera shown large, and only then.
  expect(entryFor(ADMIN_ME, true)).toMatchObject({ cameraId: 'gate', maxSeconds: 120 });
  expect(entryFor(VIEWER, true)).toBeNull();
  expect(entryFor(ADMIN_ME, false)).toBeNull();
  expect(entryFor(ADMIN_ME, true, null)).toBeNull();

  const open = vi.fn();
  clipBar(30, { cameraId: 'gate', maxSeconds: 120, open });
  fireEvent.click(screen.getByRole('button', { name: 'Analysis replay' }));
  expect(open).toHaveBeenCalledWith({ fromMs: T0, toMs: T0 + 30_000 });
});

test('the clip bar of another camera, or with no entry, has no replay action', () => {
  clipBar(30, { cameraId: 'yard', maxSeconds: 120, open: vi.fn() });
  expect(screen.queryByRole('button', { name: 'Analysis replay' })).toBeNull();
});

test('a range over the cap says the cap and does not start', () => {
  const open = vi.fn();
  clipBar(180, { cameraId: 'gate', maxSeconds: 120, open });
  const button = screen.getByRole('button', { name: 'Analysis replay' });
  expect(button).toBeDisabled();
  expect(button).toHaveAccessibleDescription('A replay takes at most 120 seconds');
  expect(button.parentElement).toHaveAttribute('title', 'A replay takes at most 120 seconds');
  fireEvent.click(button);
  expect(open).not.toHaveBeenCalled();
});

test("an event's span is its window, its first seconds when long, and never past now", () => {
  expect(eventSpan(T0, T0 + 20_000, 120, T0 + 60_000)).toEqual({
    fromMs: T0,
    toMs: T0 + 20_000,
  });
  expect(eventSpan(T0, T0 + 600_000, 120, T0 + 900_000)).toEqual({
    fromMs: T0,
    toMs: T0 + 120_000,
  });
  expect(eventSpan(T0, null, 120, T0 + 30_000)).toEqual({ fromMs: T0, toMs: T0 + 30_000 });
  // An event of no length still replays a second, but never past now.
  expect(eventSpan(T0, T0, 120, T0 + 60_000)).toEqual({ fromMs: T0, toMs: T0 + 1000 });
  expect(eventSpan(T0, T0, 120, T0 + 400)).toEqual({ fromMs: T0, toMs: T0 + 400 });
});

const SPAN = { fromMs: T0, toMs: T0 + 30_000 };

/** The view's replay, with the camera's settings open or not and a stand-in for their close. */
function liveReplay(settingsOpen = false) {
  const closeSettings = vi.fn<(after?: (closed: boolean) => void) => void>();
  const { api, requests } = clientWithAnswers({
    'GET settings': { values: [], revision: 1 },
    'GET devices/{id}/zones': [],
    'POST devices/{id}/replay': {
      replayId: 'r1',
      stream: 'sub',
      offsetMs: 0,
      notes: [],
      settings: {
        minScore: 0.6,
        minBoxHeight: 3,
        motionSensitivity: 50,
        rateFps: 5,
        labels: ['person'],
        keepWeak: false,
      },
      model: 'yolo26n',
      liveModel: 'yolo26n',
    },
    'DELETE devices/{id}/replay/{replayId}': undefined,
  });
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const hook = renderHook(
    ({ playing, settings }) => {
      const page = useRef<HTMLDivElement>(null);
      return useLiveReplay({
        device: GATE,
        playing,
        playback: PLAYBACK,
        clock,
        page,
        settingsOpen: settings,
        closeSettings,
      });
    },
    { wrapper, initialProps: { playing: true, settings: settingsOpen } },
  );
  const posts = () => requests.filter((one) => one.method === 'POST');
  return { hook, requests, sockets, closeSettings, posts };
}

test('the view going live closes the panel and cancels its replay', async () => {
  const { hook, requests, sockets } = liveReplay();
  act(() => {
    hook.result.current.entry?.open(SPAN);
  });
  expect(hook.result.current.open).toBe(true);
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });
  hook.rerender({ playing: false, settings: false });
  expect(hook.result.current.open).toBe(false);
  await waitFor(() => {
    expect(requests.find((one) => one.method === 'DELETE')?.url).toBe(
      '/api/v1/devices/gate/replay/r1',
    );
  });
});

test('a double press starts one replay, never a second that would be busy with its own', async () => {
  const { hook, posts, sockets } = liveReplay();
  act(() => {
    hook.result.current.entry?.open(SPAN);
  });
  act(() => {
    hook.result.current.entry?.open(SPAN);
  });
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });
  expect(posts()).toHaveLength(1);
});

test('with the camera settings open, the replay waits for them to close and is dropped if they stay', async () => {
  const kept = liveReplay(true);
  act(() => {
    kept.hook.result.current.entry?.open(SPAN);
  });
  // Unsaved edits: the settings ask first, and nothing holds the box meanwhile.
  expect(kept.closeSettings).toHaveBeenCalledOnce();
  expect(kept.hook.result.current.open).toBe(false);
  expect(kept.posts()).toHaveLength(0);
  // "Keep editing": the replay is dropped, and closing the settings later starts nothing.
  act(() => {
    kept.closeSettings.mock.lastCall?.[0]?.(false);
  });
  kept.hook.rerender({ playing: true, settings: false });
  expect(kept.hook.result.current.open).toBe(false);
  expect(kept.posts()).toHaveLength(0);

  const discarded = liveReplay(true);
  act(() => {
    discarded.hook.result.current.entry?.open(SPAN);
  });
  act(() => {
    discarded.closeSettings.mock.lastCall?.[0]?.(true);
  });
  // Still open for a moment (the history steps back): nothing yet.
  expect(discarded.posts()).toHaveLength(0);
  discarded.hook.rerender({ playing: true, settings: false });
  expect(discarded.hook.result.current.open).toBe(true);
  await waitFor(() => {
    expect(discarded.posts()).toHaveLength(1);
  });
});
