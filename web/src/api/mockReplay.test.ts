import { expect, test, vi } from 'vitest';
import { createMockLiveSocket, MOCK_REPLAY_BATCH_MS } from '../video/mockLive';
import { createApiClient, ApiError } from './client';
import { createMockControlPlane, MOCK_ADMIN_PASSWORD, MOCK_ADMIN_USERNAME } from './mock';
import { MOCK_REPLAY_SECONDS, mockReplayMessages } from './mockReplay';
import { isReplayTraceMessage } from './shapes';
import {
  PROBLEM_REPLAY_BUSY,
  PROBLEM_REPLAY_TOO_LONG,
  TRACE_ASSOCIATION_CODES,
  TRACE_DECODE_CODES,
  TRACE_DETECTOR_CODES,
  TRACE_DROP_CODES,
  TRACE_GAP_CODES,
  TRACE_GATE_CODES,
  TRACE_HOLD_CODES,
  TRACE_MOTION_CODES,
  TRACE_STAGES,
  TRACE_TRACK_CODES,
  TRACE_ZONE_CODES,
  type ReplayTraceMessage,
} from './types';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const VALUES = {
  minScore: 0.6,
  minBoxHeight: 3,
  motionSensitivity: 50,
  rateFps: 5,
  labels: ['person', 'vehicle'],
  keepWeak: false,
};

test('the canned trace has every stage and every code, in 1 s batches', () => {
  const messages = mockReplayMessages('r1', T0, VALUES);
  expect(messages.every(isReplayTraceMessage)).toBe(true);
  expect(messages[0]?.start?.stream).toBe('sub');
  expect(messages.at(-1)?.end).toEqual({ state: 'done', reason: '', fragmentsSkipped: 0 });
  const batches = messages.filter((one) => one.reachedMs !== undefined);
  expect(batches).toHaveLength(MOCK_REPLAY_SECONDS);
  batches.forEach((batch, second) => {
    expect(batch.reachedMs).toBe(T0 + (second + 1) * 1000);
    for (const record of batch.records ?? []) {
      expect(record.atMs).toBeGreaterThanOrEqual(T0 + second * 1000);
      expect(record.atMs).toBeLessThan(T0 + (second + 1) * 1000);
    }
  });

  const records = batches.flatMap((one) => one.records ?? []);
  const codesOf = (...stages: string[]) =>
    new Set(records.filter((one) => stages.includes(one.stage)).map((one) => one.code));
  expect(new Set(records.map((one) => one.stage))).toEqual(new Set(TRACE_STAGES));
  expect(codesOf('decode')).toEqual(new Set(TRACE_DECODE_CODES));
  expect(codesOf('motion')).toEqual(new Set(TRACE_MOTION_CODES));
  expect(codesOf('gate')).toEqual(new Set(TRACE_GATE_CODES));
  expect(codesOf('detector')).toEqual(new Set(TRACE_DETECTOR_CODES));
  expect(codesOf('filter')).toEqual(new Set(TRACE_DROP_CODES));
  expect(codesOf('tracker', 'weak_tracker')).toEqual(new Set(TRACE_ASSOCIATION_CODES));
  expect(codesOf('track')).toEqual(new Set(TRACE_TRACK_CODES));
  expect(codesOf('zone')).toEqual(new Set(TRACE_ZONE_CODES));
  expect(codesOf('gap')).toEqual(new Set(TRACE_GAP_CODES));
  expect(new Set(records.filter((one) => one.stage === 'track').map((one) => one.hold))).toEqual(
    new Set(TRACE_HOLD_CODES),
  );
});

async function signedIn() {
  const box = createMockControlPlane(T0);
  const api = createApiClient({ fetch: box.fetch });
  await api.signIn({ username: MOCK_ADMIN_USERNAME, password: MOCK_ADMIN_PASSWORD });
  const cameraId = (await api.listDevices())[0]?.id ?? '';
  return { api, cameraId };
}

const span = (seconds: number) => ({
  from: new Date(T0).toISOString(),
  to: new Date(T0 + seconds * 1000).toISOString(),
});

test('the mocked box starts a replay, refuses a second and a span over the cap', async () => {
  const { api, cameraId } = await signedIn();
  const started = await api.startReplay(cameraId, { ...span(30), values: { minScore: 0.4 } });
  expect(started.stream).toBe('sub');
  expect(started.settings.minScore).toBe(0.4);
  expect(started.notes).toContain('values_tried');

  const busy = await api.startReplay(cameraId, span(30)).catch((error: unknown) => error);
  expect(busy).toBeInstanceOf(ApiError);
  expect((busy as ApiError).problem).toMatchObject({ type: PROBLEM_REPLAY_BUSY });
  expect((busy as ApiError).problem.replayingUser).toBeTruthy();

  await api.cancelReplay(cameraId, started.replayId);
  const long = await api.startReplay(cameraId, span(121)).catch((error: unknown) => error);
  expect((long as ApiError).problem).toMatchObject({
    type: PROBLEM_REPLAY_TOO_LONG,
    maxSeconds: 120,
  });
  // Freed by the cancel: the next one starts.
  await expect(api.startReplay(cameraId, span(10))).resolves.toMatchObject({ stream: 'sub' });
});

test("the replay's socket plays its trace and nothing else, and closing it frees the box", async () => {
  const { api, cameraId } = await signedIn();
  const started = await api.startReplay(cameraId, span(30));
  vi.useFakeTimers();
  try {
    const socket = createMockLiveSocket(api.replaySocketUrl(started.replayId));
    const heard: unknown[] = [];
    let opened = false;
    socket.onopen = () => {
      opened = true;
    };
    socket.onmessage = ({ data }) => {
      heard.push(JSON.parse(String(data)));
    };
    await vi.advanceTimersByTimeAsync(MOCK_REPLAY_BATCH_MS * 3);
    expect(opened).toBe(true);
    expect(heard.length).toBe(4);
    expect(heard.every(isReplayTraceMessage)).toBe(true);
    expect((heard[0] as ReplayTraceMessage).start).toBeDefined();
    socket.close();
    await vi.advanceTimersByTimeAsync(MOCK_REPLAY_BATCH_MS * 3);
    expect(heard.length).toBe(4);
  } finally {
    vi.useRealTimers();
  }
  await expect(api.startReplay(cameraId, span(10))).resolves.toBeDefined();
});
