import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { ApiError, NetworkError, createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { clientWithAnswers } from '../../api/testClient';
import {
  PROBLEM_AI_UNAVAILABLE,
  PROBLEM_NOT_FOUND,
  PROBLEM_REPLAY_BUSY,
  PROBLEM_REPLAY_TOO_LONG,
  type ReplayStarted,
} from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { refusalOf, useReplay } from './useReplay';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const REQUEST = { from: new Date(T0).toISOString(), to: new Date(T0 + 30_000).toISOString() };

const STARTED: ReplayStarted = {
  replayId: 'r1',
  stream: 'sub',
  offsetMs: 120,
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
};

function setUp(answers: Record<string, unknown> = {}) {
  const { api, requests } = clientWithAnswers({
    'POST devices/{id}/replay': STARTED,
    'DELETE devices/{id}/replay/{replayId}': undefined,
    ...answers,
  });
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const hook = renderHook(({ camera }) => useReplay(camera), {
    wrapper,
    initialProps: { camera: 'gate' },
  });
  return { ...hook, requests, sockets };
}

async function started(answers: Record<string, unknown> = {}) {
  const setup = setUp(answers);
  act(() => {
    setup.result.current.start(REQUEST);
  });
  expect(setup.result.current.state).toBe('starting');
  expect(setup.result.current.busy).toBe(true);
  await waitFor(() => {
    expect(setup.result.current.state).toBe('running');
  });
  const socket = setup.sockets.at(-1);
  act(() => {
    socket.open();
  });
  return { ...setup, socket };
}

const deletes = (requests: { method: string; url: string }[]) =>
  requests.filter((one) => one.method === 'DELETE').map((one) => one.url);

test('a replay binds its own socket and fills the trace in as batches come', async () => {
  const { result, socket, requests } = await started();
  expect(requests[0]).toMatchObject({ method: 'POST', url: '/api/v1/devices/gate/replay' });
  expect(socket.url).toMatch(/\/api\/v1\/events\/stream\?replay=r1$/);
  expect(result.current.started?.offsetMs).toBe(120);
  expect(result.current.trace.offsetMs).toBe(120);

  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      start: { stream: 'sub', width: 640, height: 360, model: 'm', modelVersion: '1' },
    });
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      records: [{ atMs: T0, stage: 'decode', code: 'decoded' }],
      reachedMs: T0 + 1000,
    });
  });
  expect(result.current.info?.width).toBe(640);
  expect(result.current.trace.allFrames()).toHaveLength(1);
  expect(result.current.trace.reachedMs).toBe(T0 + 1000);
  expect(result.current.version).toBe(1);

  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      end: { state: 'done', reason: '', fragmentsSkipped: 0 },
    });
  });
  expect(result.current.state).toBe('done');
  expect(result.current.busy).toBe(false);
  expect(result.current.error).toBeNull();
  expect(socket.closed).toBe(true);
  // A finished replay is not cancelled.
  expect(deletes(requests)).toEqual([]);
});

test('what the replay waits for shows until its first footage and adds nothing to the trace', async () => {
  const { result, socket } = await started();
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      progress: { phase: 'loading_model', model: 'yolo26s' },
      reachedMs: 0,
    });
  });
  expect(result.current.progress).toEqual({ phase: 'loading_model', model: 'yolo26s' });
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      progress: { phase: 'waiting_detector', model: '' },
      reachedMs: 0,
    });
  });
  expect(result.current.progress?.phase).toBe('waiting_detector');
  expect(result.current.trace.allFrames()).toHaveLength(0);
  expect(result.current.version).toBe(0);

  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      start: { stream: 'sub', width: 640, height: 360, model: 'm', modelVersion: '1' },
    });
  });
  expect(result.current.progress).toBeUndefined();
  expect(result.current.info?.width).toBe(640);
});

test('closing the panel while the replay starts calls the start off, so the box frees it at once', async () => {
  // The box has not answered yet, so there is no replay id to cancel: the request itself is aborted.
  let signal: AbortSignal | null | undefined;
  const api = createApiClient({
    fetch: (_input: RequestInfo | URL, init?: RequestInit) => {
      signal = init?.signal;
      return new Promise<Response>((_resolve, reject) => {
        init?.signal?.addEventListener('abort', () => {
          reject(new DOMException('Aborted', 'AbortError'));
        });
      });
    },
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  const { result } = renderHook(() => useReplay('gate'), { wrapper });
  act(() => {
    result.current.start(REQUEST);
  });
  expect(result.current.state).toBe('starting');
  await waitFor(() => {
    expect(signal).toBeDefined();
  });
  expect(signal?.aborted).toBe(false);

  act(() => {
    result.current.cancel();
  });
  expect(signal?.aborted).toBe(true);
  expect(result.current.state).toBe('cancelled');
});

test('unmounting cancels the replay', async () => {
  const { unmount, socket, requests } = await started();
  unmount();
  expect(socket.closed).toBe(true);
  await waitFor(() => {
    expect(deletes(requests)).toEqual(['/api/v1/devices/gate/replay/r1']);
  });
});

test('a dropped socket ends the replay as failed, without reconnecting', async () => {
  const { result, socket, sockets, requests } = await started();
  act(() => {
    socket.serverCloses(1006);
  });
  expect(result.current.state).toBe('failed');
  expect(result.current.error).toEqual({ reason: 'connection' });
  expect(sockets.opened).toHaveLength(1);
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(sockets.opened).toHaveLength(1);
  expect(deletes(requests)).toEqual([]);
});

test('an unknown message type is ignored', async () => {
  const { result, socket } = await started();
  act(() => {
    socket.text({ type: 'event', event: { id: 'e1' } });
    socket.text({ type: 'replayProgress', replayId: 'r1', records: [] });
    socket.text({
      type: 'replayTrace',
      replayId: 'another',
      records: [{ atMs: T0, stage: 'decode', code: 'decoded' }],
    });
    socket.onmessage?.({ data: 'not json' });
  });
  expect(result.current.state).toBe('running');
  expect(result.current.trace.allFrames()).toHaveLength(0);
  expect(result.current.version).toBe(0);
});

test('a failed end says its reason', async () => {
  const { result, socket } = await started();
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      end: { state: 'failed', reason: 'start_gone', fragmentsSkipped: 2 },
    });
  });
  expect(result.current.state).toBe('failed');
  expect(result.current.error).toEqual({ reason: 'start_gone' });
  expect(result.current.end?.fragmentsSkipped).toBe(2);
});

test('the busy refusal names who is replaying', async () => {
  const sockets = fakeSockets();
  const api = createApiClient({
    fetch: () =>
      Promise.resolve(
        Response.json(
          { type: PROBLEM_REPLAY_BUSY, title: 'Busy', status: 409, replayingUser: 'Dana' },
          { status: 409 },
        ),
      ),
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  const { result } = renderHook(() => useReplay('gate'), { wrapper });
  act(() => {
    result.current.start(REQUEST);
  });
  await waitFor(() => {
    expect(result.current.state).toBe('failed');
  });
  expect(result.current.error).toEqual({ reason: 'replay_busy', replayingUser: 'Dana' });
  expect(sockets.opened).toHaveLength(0);
});

test('a refusal is read by its problem type', () => {
  const problem = (type: string, status: number, extra = {}) =>
    new ApiError({ type, title: 'x', status, ...extra });
  expect(refusalOf(problem(PROBLEM_REPLAY_TOO_LONG, 422, { maxSeconds: 120 }))).toEqual({
    reason: 'replay_too_long',
    maxSeconds: 120,
  });
  expect(refusalOf(problem(PROBLEM_AI_UNAVAILABLE, 503))).toEqual({ reason: 'ai_unavailable' });
  expect(refusalOf(problem(PROBLEM_NOT_FOUND, 404))).toEqual({ reason: 'no_recording' });
  expect(refusalOf(new NetworkError(new Error('off')))).toEqual({ reason: 'network' });
});

test('replaying again cancels the one running first', async () => {
  const { result, socket, requests } = await started();
  act(() => {
    result.current.start(REQUEST);
  });
  expect(socket.closed).toBe(true);
  await waitFor(() => {
    expect(result.current.state).toBe('running');
  });
  expect(deletes(requests)).toEqual(['/api/v1/devices/gate/replay/r1']);
  expect(requests.filter((one) => one.method === 'POST')).toHaveLength(2);
});

test('fields proto3 leaves out at their defaults are read as them, and the message is kept', async () => {
  const { result, socket } = await started();
  act(() => {
    // No `code` on the decode record, no `code`, `track` or `x1` (0) on a box, no `modelVersion`;
    // an end with no reason and no skipped fragments.
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      start: { stream: 'sub', width: 640, height: 360, model: 'm' },
      records: [
        { atMs: T0, stage: 'decode' },
        {
          atMs: T0,
          stage: 'detector',
          code: 'detected',
          value: 0.7,
          boxes: [{ y1: 0.1, x2: 0.2, y2: 0.4, score: 0.7, label: 'person' }],
        },
      ],
      reachedMs: T0 + 1000,
    });
    socket.text({ type: 'replayTrace', replayId: 'r1', end: { state: 'done' } });
  });
  expect(result.current.info?.modelVersion).toBe('');
  const frame = result.current.trace.at(T0, 'sub');
  expect(frame?.records[0]?.code).toBe('');
  expect(frame?.detector?.boxes?.[0]).toEqual({
    x1: 0,
    y1: 0.1,
    x2: 0.2,
    y2: 0.4,
    score: 0.7,
    label: 'person',
    code: '',
    track: 0,
  });
  expect(result.current.end).toEqual({ state: 'done', reason: '', fragmentsSkipped: 0 });
  expect(result.current.state).toBe('done');
  expect(result.current.partlyRead).toBe(false);
  expect(result.current.error).toBeNull();
});

test('a done replay with a reason read only part of the span, and says why', async () => {
  const { result, socket } = await started();
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      end: { state: 'done', reason: 'read_busy', fragmentsSkipped: 3 },
    });
  });
  expect(result.current.state).toBe('done');
  expect(result.current.partlyRead).toBe(true);
  expect(result.current.error).toEqual({ reason: 'read_busy' });
});

test('another camera starts from an empty trace, and its replay is stopped', async () => {
  const { result, socket, rerender, requests } = await started();
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      records: [{ atMs: T0, stage: 'decode', code: 'decoded' }],
      reachedMs: T0 + 1000,
    });
  });
  expect(result.current.trace.allFrames()).toHaveLength(1);
  rerender({ camera: 'yard' });
  expect(result.current.state).toBe('idle');
  expect(result.current.trace.allFrames()).toHaveLength(0);
  expect(result.current.started).toBeUndefined();
  expect(socket.closed).toBe(true);
  await waitFor(() => {
    expect(deletes(requests)).toEqual(['/api/v1/devices/gate/replay/r1']);
  });
});

test('cancel stops the replay and frees the box', async () => {
  const { result, socket, requests } = await started();
  act(() => {
    result.current.cancel();
  });
  expect(result.current.state).toBe('cancelled');
  expect(socket.closed).toBe(true);
  await waitFor(() => {
    expect(deletes(requests)).toEqual(['/api/v1/devices/gate/replay/r1']);
  });
});
