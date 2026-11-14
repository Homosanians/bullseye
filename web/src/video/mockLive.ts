/*
 * The live socket of the in-memory box, used with src/api/mock.ts by `npm run dev` and by the
 * e2e build. Like the mocked API it never touches the network, and it is not part of a
 * production bundle (scripts/check-bundle.mjs looks for MOCK_LIVE_MARK).
 *
 * It has no picture. There is no encoded video in this repository, and bytes that are not
 * video would only make a real media source fail. So it speaks the socket's control flow:
 * it opens, describes a stream or not, and closes with the server's codes. That a browser
 * shows the media core's real output was measured by the reviewers of Tasks 4 and 14 and is
 * tested against the running stack in Task 37, not here.
 *
 * By default every stream closes with 4004, "no stream yet", so a tile says it waits for the
 * camera. One camera, `gate`, describes its stream and then stays silent: its tile sets up a
 * real media source and says it connects. A test can pass a script of its own.
 */
import { CLOSE_NO_STREAM, type LiveInit, type WebSocketLike } from './liveStream';
import { liveFramesMark } from '../screens/liveEdge';
import { mockReplay } from '../api/mockReplay';
import {
  listenToAutotrack,
  listenToFollow,
  runningFollow,
  runningFollowStarts,
} from '../api/mockFollow';

/** The mocked box's description of a stream. It has no clock and no cache, so it says neither `startMs`, `cameraOffsetMs` nor `backlogMs`. */
type MockInit = Omit<LiveInit, 'startMs' | 'cameraOffsetMs' | 'backlogMs'>;

export const MOCK_LIVE_MARK = 'sim-live-socket-1';

export type MockLiveScript =
  /** Opens, then closes with 4004. */
  | { kind: 'no-stream' }
  /** Opens and describes the stream; no media follows. */
  | { kind: 'silent'; init: MockInit }
  /**
   * Opens, describes the stream, then sends opaque bytes: 24 where the init segment would be
   * and `frames` messages of 1, 2, 3… bytes. Only for a media source that is a stand-in too.
   */
  | { kind: 'frames'; init: MockInit; frames: number; close?: number };

const STREAMS: Record<string, MockInit> = {
  main: { codec: 'hvc1.1.6.L150.90', width: 3840, height: 2160 },
  sub: { codec: 'avc1.64001E', width: 640, height: 360 },
};

/** The one mocked camera whose stream is described. */
const DESCRIBED_DEVICE = 'gate';

/** What the mocked box does with a socket to this address. */
export function mockLiveScript(url: string): MockLiveScript {
  // A stream switched to asks for a keyframe (`?keyframe=1`): the query changes nothing here.
  const match = /\/devices\/([^/]+)\/live\/(main|sub)(?:\?[^/]*)?$/.exec(url);
  const init = STREAMS[match?.[2] ?? ''];
  if (!match || !init || decodeURIComponent(match[1] ?? '') !== DESCRIBED_DEVICE) {
    return { kind: 'no-stream' };
  }
  return { kind: 'silent', init };
}

const eventSockets = new Set<WebSocketLike>();

/**
 * Every live socket the mock made, and whether it is closed now. A browser test reads them as
 * `window.__mockLiveSockets()` to count the streams a page keeps open (the mock is not in a
 * production bundle, so neither is this).
 */
const liveSockets: { url: string; closed: boolean }[] = [];
if (typeof window !== 'undefined') {
  (window as unknown as { __mockLiveSockets?: () => typeof liveSockets }).__mockLiveSockets = () =>
    liveSockets.map((socket) => ({ ...socket }));
  // The mock's streams have no picture, so no tile ever receives frames: a browser test says a
  // camera does (`window.__mockLiveFrames('gate')`), as a playing live picture would.
  (window as unknown as { __mockLiveFrames?: (deviceId: string) => void }).__mockLiveFrames = (
    deviceId,
  ) => {
    liveFramesMark(deviceId).receiving(true);
  };
}

/** An events socket (the log screen's): it opens and stays open, and hears `emitMockBoxEvent`. */
function createMockEventsSocket(): WebSocketLike & { readonly label: string } {
  const socket: WebSocketLike & { readonly label: string } = {
    label: MOCK_LIVE_MARK,
    binaryType: '',
    onopen: null,
    onmessage: null,
    onclose: null,
    onerror: null,
    close() {
      eventSockets.delete(socket);
      unlisten();
    },
  };
  eventSockets.add(socket);
  // A follow's start and end (1k D12), as the box says them to every viewer of the camera.
  const unlisten = listenToAutotrack((change) => {
    if (eventSockets.has(socket)) {
      socket.onmessage?.({ data: JSON.stringify({ type: 'autotrack', autotrack: change }) });
    }
  });
  setTimeout(() => {
    if (!eventSockets.has(socket)) return;
    socket.onopen?.();
    // As the box: each follow under way comes first, as its start, so a page that opens during one shows its badge.
    for (const change of runningFollowStarts()) {
      socket.onmessage?.({ data: JSON.stringify({ type: 'autotrack', autotrack: change }) });
    }
  }, 0);
  return socket;
}

/** How often the mocked follow socket says the followed person's box: the box's detector steps at 5 fps, the mock at 2. */
export const MOCK_FOLLOW_STEP_MS = 500;

/**
 * A camera's follow socket (`devices/{id}/ptz/follow/stream`, 1k Task 10): it opens and stays open, says the box of the
 * person followed at every step while a follow runs (swaying a little, as a person standing does), and the follow's
 * end. Nothing while nothing is followed, as on the box.
 */
function createMockFollowSocket(cameraId: string): WebSocketLike & { readonly label: string } {
  let closed = false;
  let step = 0;
  let timer: ReturnType<typeof setInterval> | null = null;
  const socket: WebSocketLike & { readonly label: string } = {
    label: MOCK_LIVE_MARK,
    binaryType: '',
    onopen: null,
    onmessage: null,
    onclose: null,
    onerror: null,
    close() {
      closed = true;
      unlisten();
      if (timer !== null) clearInterval(timer);
    },
  };
  const unlisten = listenToFollow(cameraId, (message) => {
    if (!closed) socket.onmessage?.({ data: JSON.stringify(message) });
  });
  setTimeout(() => {
    if (closed) return;
    socket.onopen?.();
    timer = setInterval(() => {
      const follow = runningFollow(cameraId);
      if (closed || follow === undefined) return;
      step += 1;
      const sway = Math.sin(step / 2) * 0.01;
      socket.onmessage?.({
        data: JSON.stringify({
          type: 'box',
          trackId: follow.trackId,
          label: follow.label,
          box: { ...follow.box, x: follow.box.x + sway },
          matched: true,
          at: new Date().toISOString(),
        }),
      });
    }, MOCK_FOLLOW_STEP_MS);
  }, 0);
  return socket;
}

/** Says an event to every open mocked events socket, as the server's `{ type: 'event', event }` message. */
export function emitMockBoxEvent(event: unknown): void {
  for (const socket of eventSockets) {
    socket.onmessage?.({ data: JSON.stringify({ type: 'event', event }) });
  }
}

/** How long the mocked replay takes to send one second of footage: the 30 s trace fills in over 6 s. */
export const MOCK_REPLAY_BATCH_MS = 200;

/**
 * An events socket bound to an analysis replay (`?replay=<id>`): it plays that replay's canned
 * trace, one message per `MOCK_REPLAY_BATCH_MS`, and nothing else (no box events). Closing it
 * cancels the replay, as on the box; an unknown replay closes it at once.
 */
function createMockReplaySocket(replayId: string): WebSocketLike & { readonly label: string } {
  const replay = mockReplay(replayId);
  let timer: ReturnType<typeof setTimeout> | null = null;
  let closed = false;
  const socket: WebSocketLike & { readonly label: string } = {
    label: MOCK_LIVE_MARK,
    binaryType: '',
    onopen: null,
    onmessage: null,
    onclose: null,
    onerror: null,
    close() {
      if (closed) return;
      closed = true;
      if (timer !== null) clearTimeout(timer);
      if (replay) {
        replay.cancelled = true;
        replay.finish();
      }
    },
  };
  let next = 0;
  const play = () => {
    timer = null;
    if (closed || !replay || replay.cancelled) return;
    const message = replay.messages[next];
    if (message === undefined) return;
    next += 1;
    socket.onmessage?.({ data: JSON.stringify(message) });
    if (next >= replay.messages.length) {
      replay.finish();
      return;
    }
    timer = setTimeout(play, MOCK_REPLAY_BATCH_MS);
  };
  timer = setTimeout(() => {
    if (closed) return;
    if (!replay) {
      closed = true;
      socket.onclose?.({ code: CLOSE_NO_STREAM });
      return;
    }
    socket.onopen?.();
    play();
  }, 0);
  return socket;
}

/** A socket that never touches the network. Everything it says arrives on a later task, as from a network. */
export function createMockLiveSocket(
  url: string,
  script?: MockLiveScript,
): WebSocketLike & { readonly label: string } {
  // Before the plain events socket: a replay's socket hears no box events (D11).
  const replay = /\/events\/stream\?(?:.*&)?replay=([^&]+)/.exec(url);
  if (script === undefined && replay) {
    return createMockReplaySocket(decodeURIComponent(replay[1] ?? ''));
  }
  if (script === undefined && /\/events\/stream(?:\?.*)?$/.test(url)) {
    return createMockEventsSocket();
  }
  const follow = /\/devices\/([^/]+)\/ptz\/follow\/stream$/.exec(url);
  if (script === undefined && follow) {
    return createMockFollowSocket(decodeURIComponent(follow[1] ?? ''));
  }
  script ??= mockLiveScript(url);
  const timers = new Set<ReturnType<typeof setTimeout>>();
  let closed = false;
  const book = { url, closed: false };
  liveSockets.push(book);

  const socket: WebSocketLike & { readonly label: string } = {
    label: MOCK_LIVE_MARK,
    binaryType: 'blob',
    onopen: null,
    onmessage: null,
    onclose: null,
    onerror: null,
    close() {
      closed = true;
      book.closed = true;
      for (const timer of timers) clearTimeout(timer);
      timers.clear();
    },
  };

  const steps: (() => void)[] = [() => socket.onopen?.()];
  const say = (data: unknown) => steps.push(() => socket.onmessage?.({ data }));
  const end = (code: number) =>
    steps.push(() => {
      closed = true;
      book.closed = true;
      socket.onclose?.({ code });
    });

  if (script.kind === 'no-stream') {
    end(CLOSE_NO_STREAM);
  } else {
    say(JSON.stringify({ type: 'init', ...script.init }));
    if (script.kind === 'frames') {
      say(new ArrayBuffer(24));
      for (let frame = 1; frame <= script.frames; frame++) say(new ArrayBuffer(frame));
      if (script.close !== undefined) end(script.close);
    }
  }

  // One step per task, in order, so the listeners are set before the first one runs.
  const run = (index: number) => {
    const step = steps[index];
    if (!step) return;
    const timer = setTimeout(() => {
      timers.delete(timer);
      if (closed) return;
      step();
      run(index + 1);
    }, 0);
    timers.add(timer);
  };
  run(0);

  return socket;
}
