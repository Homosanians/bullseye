import { createContext } from 'react';
import { FRAME_BYTES, TALK_RATE } from './talkWorklet.js';
import { startMicrophone, type StartMicrophone } from './micCapture';
import { talkSettings } from './talkSettings';

/** The talk socket as the session uses it: the browser's `WebSocket`, or a test's fake. */
export interface TalkSocketLike {
  binaryType: string;
  /** Bytes sent but not yet on the wire. */
  readonly bufferedAmount: number;
  onopen: (() => void) | null;
  onclose: ((event: { code: number }) => void) | null;
  onerror: (() => void) | null;
  send(data: string | ArrayBuffer): void;
  close(code?: number): void;
}

/** What a talk needs from the browser; a test gives fakes (`TalkContext`). */
export interface TalkDeps {
  openSocket: (url: string) => TalkSocketLike;
  startMicrophone: StartMicrophone;
}

export const TalkContext = createContext<TalkDeps>({
  openSocket: (url) => new WebSocket(url) as unknown as TalkSocketLike,
  startMicrophone,
});

/** The box's close codes of the talk socket (D15). */
export const TALK_CLOSE_UNSUPPORTED = 4004;
export const TALK_CLOSE_BUSY = 4009;
export const TALK_CLOSE_SPEAKER_LOST = 4010;

/** How a talk ended without being let go: the microphone failed, or the box closed the socket. */
export type TalkEnd = { kind: 'mic'; error: unknown } | { kind: 'closed'; code: number };

/**
 * The most the socket may hold unsent before a new frame is dropped: 8 frames (160 ms). A slow
 * link then loses voice rather than falling ever further behind, as the box drops its oldest.
 */
export const TALK_BACKLOG_BYTES = 8 * FRAME_BYTES;

export interface TalkSession {
  /** Ends the talk: every microphone track stopped, the socket closed. Safe twice. */
  stop: () => void;
  /** How many frames were dropped because the socket was behind (for the debug window). */
  dropped: () => number;
}

/**
 * One press of "Hold to talk" (D15): the microphone first, then the socket, which says the rate
 * in its first message and then takes a 640-byte frame every 20 ms. Frames before the socket is
 * open are dropped (the box holds the first second while the camera's speaker opens). `onEnd` is
 * called once if the talk ends by itself; never after `stop`.
 */
export function startTalk(
  url: string,
  deps: TalkDeps,
  handlers: { onLevel: (level: number) => void; onEnd: (end: TalkEnd) => void },
): TalkSession {
  let over = false;
  let socket: TalkSocketLike | null = null;
  let open = false;
  let dropped = 0;

  // This browser's microphone and shaping (talkSettings.ts), as they are at the press.
  const mic = deps.startMicrophone(
    {
      onFrame: (frame) => {
        if (over || !open || !socket || frame.byteLength !== FRAME_BYTES) return;
        if (socket.bufferedAmount > TALK_BACKLOG_BYTES) {
          dropped += 1;
          return;
        }
        socket.send(frame);
      },
      onLevel: (level) => {
        if (!over) handlers.onLevel(level);
      },
    },
    talkSettings(),
  );

  const finish = (end: TalkEnd | null) => {
    if (over) return;
    over = true;
    mic.stop();
    const held = socket;
    socket = null;
    if (held) {
      held.onopen = null;
      held.onclose = null;
      held.onerror = null;
      held.close(1000);
    }
    if (end) handlers.onEnd(end);
  };

  mic.ready.then(
    () => {
      if (over) return;
      const opened = deps.openSocket(url);
      socket = opened;
      opened.binaryType = 'arraybuffer';
      opened.onopen = () => {
        if (over) return;
        opened.send(JSON.stringify({ sampleRate: TALK_RATE }));
        open = true;
      };
      opened.onclose = (event) => {
        socket = null;
        finish({ kind: 'closed', code: event.code });
      };
    },
    (error: unknown) => {
      finish({ kind: 'mic', error });
    },
  );

  return {
    stop: () => {
      finish(null);
    },
    dropped: () => dropped,
  };
}
