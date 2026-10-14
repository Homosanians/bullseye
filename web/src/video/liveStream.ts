/*
 * One live stream over a WebSocket, as the media core sends it and the control host relays it:
 *
 *   1. a text message that describes the stream: {"type":"init","codec":"avc1.64001F","width":640,"height":360}
 *   2. a binary message: the MP4 init segment
 *   3. binary messages, one MP4 fragment (one frame) each; the first ones come in a burst, from
 *      the newest keyframe on, so a picture is there at once
 *
 * Every connection starts a new MP4 timeline at zero. The server closes with a code that says
 * what to do, and this class keeps the stream coming until it is stopped:
 *
 *   4001  the stream restarted (the camera reconnected, or changed its settings): connect again
 *         at once and go on saying "playing", so the last picture stays; a second 4001 before
 *         anything played waits like any other failure
 *   4002  this viewer was too slow: connect again after the usual wait
 *   4004  no such stream, no keyframe yet, the recorder does not answer, or every viewer place
 *         is taken: wait at least a second, and say "waiting"
 *   1001  the server is going away: wait at least a second
 *   else  (1006: the connection broke or was refused) the usual wait
 *
 * The usual wait doubles from half a second to five seconds with every failure in a row. The
 * count of failures starts over only after STABLE_PLAY_MS of playback on one connection: the
 * first bytes prove nothing, and a count reset by them would turn "too slow" and "the browser
 * refuses these bytes" into loops without a pause.
 *
 * A connection that delivers nothing for MEDIA_TIMEOUT_MS is closed and made again: a laptop
 * that slept or a network that went away does not always close a socket.
 */

export interface LiveInit {
  codec: string;
  width: number;
  height: number;
}

/**
 * `connecting`: the first attempt. `playing`: pictures arrive. `reconnecting`: the connection
 * ended and is being made again. `waiting`: the server has no stream of this camera now.
 * `failed`: the browser could not play what arrived (detail says why); it is tried again.
 * `unsupported`: this device cannot decode the codec (detail names it); final.
 * `signedOut`: the session ended; final.
 */
export type LiveState =
  'connecting' | 'playing' | 'reconnecting' | 'waiting' | 'failed' | 'unsupported' | 'signedOut';

/** What of WebSocket this uses, so a test or the mocked API can stand in for it. */
export interface WebSocketLike {
  binaryType: string;
  onopen: (() => void) | null;
  onmessage: ((event: { data: unknown }) => void) | null;
  onclose: ((event: { code: number }) => void) | null;
  onerror: (() => void) | null;
  close(): void;
}

export const CLOSE_GOING_AWAY = 1001;
export const CLOSE_RESTARTED = 4001;
export const CLOSE_TOO_SLOW = 4002;
export const CLOSE_NO_STREAM = 4004;

const FIRST_DELAY_MS = 500;
const MAX_DELAY_MS = 5000;
const MIN_WAIT_FOR_STREAM_MS = 1000;
/** How long one connection must have played before the count of failures starts over. */
export const STABLE_PLAY_MS = 5000;
/**
 * A connection without a media message for this long is given up. It must be longer than any
 * silence the server allows: a frame is sent when the next one arrives, the recorder supports
 * cameras of one frame in 16 s, and the server itself ends a stream (4001) when a frame comes
 * more than 30 s after the one before. So 30 s, and 5 s for the way here.
 */
export const MEDIA_TIMEOUT_MS = 35_000;

/** How long to wait before connecting again, after `attempt` failures in a row. See the top of the file. */
export function reconnectDelay(attempt: number, closeCode: number | null): number {
  const backoff = Math.min(MAX_DELAY_MS, FIRST_DELAY_MS * 2 ** Math.min(attempt, 10));
  if (closeCode === CLOSE_RESTARTED) return attempt === 0 ? 0 : backoff;
  if (closeCode === CLOSE_NO_STREAM || closeCode === CLOSE_GOING_AWAY) {
    return Math.max(MIN_WAIT_FOR_STREAM_MS, backoff);
  }
  return backoff;
}

function isInit(value: unknown): value is LiveInit & { type: 'init' } {
  if (typeof value !== 'object' || value === null) return false;
  const record = value as Record<string, unknown>;
  return (
    record.type === 'init' &&
    typeof record.codec === 'string' &&
    typeof record.width === 'number' &&
    typeof record.height === 'number'
  );
}

function parseInit(data: unknown): LiveInit | null {
  if (typeof data !== 'string') return null;
  try {
    const parsed: unknown = JSON.parse(data);
    return isInit(parsed)
      ? { codec: parsed.codec, width: parsed.width, height: parsed.height }
      : null;
  } catch {
    return null;
  }
}

export interface LiveStreamOptions {
  url: string;
  createSocket?: (url: string) => WebSocketLike;
  /** The stream's description, at the start of every connection. Return false when it cannot be played. */
  onInit: (init: LiveInit) => boolean;
  /** Every binary message, in order: the init segment, then the fragments. */
  onData: (bytes: ArrayBuffer) => void;
  /** Called when the state or its detail changes, not at every attempt. */
  onState: (state: LiveState, detail?: string) => void;
  /**
   * Asked STABLE_PLAY_MS after a connection's first picture, and again every STABLE_PLAY_MS
   * until it says yes: is the picture really moving? Without it, a lasting connection counts.
   */
  isPlaying?: () => boolean;
  /**
   * Asked when a connection ended before it opened. A refused upgrade cannot say why, so a
   * lost session looks like any broken connection. Resolve false when the session is gone.
   */
  checkSession?: () => Promise<boolean>;
}

export class LiveStream {
  private socket: WebSocketLike | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private stableTimer: ReturnType<typeof setTimeout> | null = null;
  private silenceTimer: ReturnType<typeof setTimeout> | null = null;
  private lastMediaAt = 0;
  /** Failures in a row. */
  private attempt = 0;
  private stopped = true;
  private shown: [LiveState, string | undefined] | null = null;

  constructor(private readonly options: LiveStreamOptions) {}

  start(): void {
    this.stop();
    this.stopped = false;
    this.attempt = 0;
    this.shown = null;
    this.connect();
  }

  /** Closes the socket and cancels every timer. Nothing is reported after it. */
  stop(): void {
    this.stopped = true;
    if (this.reconnectTimer !== null) clearTimeout(this.reconnectTimer);
    this.reconnectTimer = null;
    this.drop();
  }

  /**
   * The player could not play what arrived. The connection is closed and made again after
   * the usual wait, with a new player.
   */
  fail(reason: string): void {
    if (this.stopped) return;
    if (this.socket) this.retry(this.socket, null, ['failed', reason]);
    else this.show('failed', reason);
  }

  private show(state: LiveState, detail?: string): void {
    if (this.shown?.[0] === state && this.shown[1] === detail) return;
    this.shown = [state, detail];
    this.options.onState(state, detail);
  }

  private connect(): void {
    const create =
      this.options.createSocket ?? ((address: string) => new WebSocket(address) as WebSocketLike);
    // Only the first attempt is "connecting"; later ones keep saying what went wrong, or that it plays.
    if (this.shown === null) this.show('connecting');
    const socket = create(this.options.url);
    this.socket = socket;
    socket.binaryType = 'arraybuffer';
    let opened = false;
    let described = false;
    let binaryMessages = 0;
    this.lastMediaAt = Date.now();
    this.watchSilence(socket);

    socket.onopen = () => {
      opened = true;
    };
    socket.onmessage = (event) => {
      if (this.stopped || this.socket !== socket) return;
      if (!described) {
        const init = parseInit(event.data);
        if (init === null) {
          // Not what a media core says first. Closing asks for a fresh start.
          this.retry(socket, null);
          return;
        }
        described = true;
        if (!this.options.onInit(init)) {
          this.stop();
          this.show('unsupported', init.codec);
        }
        return;
      }
      if (!(event.data instanceof ArrayBuffer)) return;
      binaryMessages += 1;
      this.lastMediaAt = Date.now();
      this.options.onData(event.data);
      // `onData` may have failed the stream or stopped it.
      if (this.socket !== socket || binaryMessages !== 2) return;
      // The first binary message is the init segment; the second is the first picture.
      this.show('playing');
      this.watchStability(socket);
    };
    socket.onclose = (event) => {
      const refused = !opened;
      const explained = event.code >= 4000 || event.code === CLOSE_GOING_AWAY;
      this.retry(socket, event.code);
      if (refused && !explained) this.askSession();
    };
    socket.onerror = () => {
      // A close follows every error; the close decides.
    };
  }

  private watchStability(socket: WebSocketLike): void {
    this.stableTimer = setTimeout(() => {
      this.stableTimer = null;
      if (this.stopped || this.socket !== socket) return;
      if (this.options.isPlaying?.() ?? true) this.attempt = 0;
      else this.watchStability(socket);
    }, STABLE_PLAY_MS);
  }

  private watchSilence(socket: WebSocketLike): void {
    const left = this.lastMediaAt + MEDIA_TIMEOUT_MS - Date.now();
    this.silenceTimer = setTimeout(
      () => {
        this.silenceTimer = null;
        if (this.stopped || this.socket !== socket) return;
        if (Date.now() - this.lastMediaAt >= MEDIA_TIMEOUT_MS) this.retry(socket, null);
        else this.watchSilence(socket);
      },
      Math.max(0, left),
    );
  }

  private retry(
    socket: WebSocketLike,
    code: number | null,
    report?: [LiveState, string | undefined],
  ): void {
    if (this.stopped || this.socket !== socket) return;
    this.drop();
    const delay = reconnectDelay(this.attempt, code);
    // The stream restarted under a player that plays: the next picture follows the last one.
    const quiet = code === CLOSE_RESTARTED && this.attempt === 0 && this.shown?.[0] === 'playing';
    this.attempt += 1;
    if (report) this.show(...report);
    else if (!quiet) this.show(code === CLOSE_NO_STREAM ? 'waiting' : 'reconnecting');
    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = null;
      if (!this.stopped) this.connect();
    }, delay);
  }

  private askSession(): void {
    if (this.stopped || !this.options.checkSession) return;
    this.options.checkSession().then(
      (signedIn) => {
        if (signedIn || this.stopped) return;
        this.stop();
        this.show('signedOut');
      },
      () => {
        // No answer: the box is down or unreachable, which the reconnecting already says.
      },
    );
  }

  private drop(): void {
    if (this.stableTimer !== null) clearTimeout(this.stableTimer);
    if (this.silenceTimer !== null) clearTimeout(this.silenceTimer);
    this.stableTimer = null;
    this.silenceTimer = null;
    const socket = this.socket;
    this.socket = null;
    if (socket) {
      socket.onopen = null;
      socket.onmessage = null;
      socket.onclose = null;
      socket.onerror = null;
      socket.close();
    }
  }
}
