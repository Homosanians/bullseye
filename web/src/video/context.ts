import { createContext } from 'react';
import type { ConnectionSlots, PreparedOne } from './liveGrid';
import type { WebSocketLike } from './liveStream';
import type { KeepRanking } from './keepRanking';
import type { FetchBytes } from './recordedPlayer';
import type { GrayFrame } from './imageShift';
import { readVideoFrame } from './pictureFrame';

/**
 * How a tile opens its socket. Undefined means the browser's `WebSocket`, which is what a
 * production build has. A build with the mocked API sets the mock's socket (src/video/mockLive.ts)
 * in `main.tsx`, so that no tile reaches for a server that is not there.
 */
export const LiveSocketContext = createContext<((url: string) => WebSocketLike) | undefined>(
  undefined,
);

/** A socket that stays connecting for ever, for a test or a page that wants tiles and no streams. */
export function idleSocket(): WebSocketLike {
  return {
    binaryType: '',
    onopen: null,
    onmessage: null,
    onclose: null,
    onerror: null,
    close: () => undefined,
  };
}

/** What the live grid shares between its tiles. A tile outside a grid has none of it and just plays. */
export interface LiveGridShared {
  /** The places for simultaneous streams. */
  slots: ConnectionSlots;
  /** Resolves false when the session is gone; one request for all tiles. */
  checkSession: () => Promise<boolean>;
  /** Says a tile's new state to a screen reader. Tiles call it only while they hold the focus. */
  announce: (text: string) => void;
  /** The one tile of the grid whose main stream is opened out of sight. */
  prepared?: PreparedOne;
  /** Who keeps a place first when tiles out of view keep their sub streams open (View options). */
  ranking?: KeepRanking;
}

export const LiveGridContext = createContext<LiveGridShared | null>(null);

/**
 * How the player of recordings fetches a file. Undefined means the browser's `fetch`, which is
 * what a production build has. A build with the mocked API sets one in `main.tsx` that says at
 * once that the demo has no recordings, so that no request reaches a server that is not there.
 */
export const FetchBytesContext = createContext<FetchBytes | undefined>(undefined);

/**
 * How the click-to-move calibration reads the live picture to measure a turn from it. The browser's video by default; a test
 * passes synthetic frames.
 */
export const PictureFrameContext =
  createContext<(video: HTMLVideoElement | null) => GrayFrame | null>(readVideoFrame);
