/*
 * One live stream over a WebSocket, as the media core sends it and the control host relays it:
 *
 *   1. a text message that describes the stream:
 *      {"type":"init","codec":"avc1.64001F","width":640,"height":360,"startMs":1791792001040.011,
 *       "backlogMs":1240}
 *      where `startMs` (since Task 41) is the moment of the stream's time zero on the server's
 *      clock, in Unix milliseconds, and `cameraOffsetMs`, when the camera's sender reports have
 *      told its clock, how far that clock is from the server's for this stream: two streams of
 *      one camera are lined up by them. `backlogMs` (since Task 37) is how far the first burst
 *      reaches on the stream's timeline
 *   2. a binary message: the MP4 init segment
 *   3. binary messages, one MP4 fragment (one frame) each; the first ones come in a burst, from
 *      the newest keyframe on, so a picture is there at once; between them, now and then, a text
 *      message {"type":"clock","cameraOffsetMs":-12.5} when the camera's clock became known or
 *      moved
 *
 * Every connection starts a new MP4 timeline at zero. The server closes with a code that says
 * what to do, and this class keeps the stream coming until it is stopped:
 *
 *   4001  the stream restarted (the camera reconnected, or changed its settings): connect again
 *         at once and go on saying "playing", so the last picture stays; a second 4001 before
 *         anything played waits like any other failure. The restarted stream has no keyframe
 *         for a moment and answers 4004: for RESTART_GRACE_MS after the 4001 that is expected,
 *         changes nothing that is shown, and is asked again every RESTART_RETRY_MS
 *   4002  this viewer was too slow: connect again after the usual wait
 *   4004  no such stream, no keyframe yet, or every viewer place is taken: wait one second,
 *         then two (never more: a camera coming back should show soon), and say "waiting"
 *   1001  the server is going away (or the preview's adoption ended): wait at least a second
 *   4401  the session ended: the next attempt is refused, and the session check then says signed out
 *   else  (1006: the connection broke or was refused, a recorder that does not answer
 *         included: the control host refuses the upgrade with 503) the usual wait
 *
 * The usual wait doubles from half a second to five seconds with every failure in a row. The
 * count of failures starts over only after STABLE_PLAY_MS of playback on one connection: the
 * first bytes prove nothing, and a count reset by them would turn "too slow" and "the browser
 * refuses these bytes" into loops without a pause.
 *
 * A connection that delivers nothing for MEDIA_TIMEOUT_MS is closed and made again: a laptop
 * that slept or a network that went away does not always close a socket. Long before that,
 * after three seconds or three frame intervals without a frame, the stream says "stalled":
 * the socket is kept, but a still picture is no longer called live. The next frame clears it.
 */
import type { NetworkTally } from './statsProbe';

export interface LiveInit {
  codec: string;
  width: number;
  height: number;
  /**
   * The server-clock moment of this connection's time zero, in Unix milliseconds: a frame at
   * `t` seconds of the media timeline is at `startMs + 1000 t`. Null from a server that does
   * not say it; a hand-over to another stream then cannot be lined up by time.
   */
  startMs: number | null;
  /**
   * How far the camera's own clock is from that moment's, in milliseconds: `startMs +
   * cameraOffsetMs + 1000 t` is the frame's moment on the camera's clock, which one camera keeps
   * for all its streams. Null while the server does not know it.
   */
  cameraOffsetMs: number | null;
  /**
   * How far the first burst reaches on this connection's timeline, in milliseconds: the newest
   * cached frame starts there, and the buffer ends there once the burst is in. A player starts
   * its picture close behind it, at the live moment, and not at the keyframe the burst begins
   * with, which may be a whole group of pictures old. Null from a server that does not say it.
   */
  backlogMs: number | null;
}

/**
 * `connecting`: the first attempt. `playing`: pictures arrive. `catchingUp` (said by the
 * player, not the stream): pictures arrive, and the first one is not live yet. `stalled`: the connection is
 * there and no picture has come for a while. `reconnecting`: the connection
 * ended and is being made again. `waiting`: the server has no stream of this camera now.
 * `failed`: the browser could not play what arrived (detail says why); it is tried again.
 * `unsupported`: this device cannot decode the codec (detail names it); final.
 * `signedOut`: the session ended; final.
 */
export type LiveState =
  | 'connecting'
  | 'playing'
  | 'catchingUp'
  | 'stalled'
  | 'reconnecting'
  | 'waiting'
  | 'failed'
  | 'unsupported'
  | 'signedOut';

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
const MAX_WAIT_FOR_STREAM_MS = 2000;
/** For this long after a restart (4001) "no stream yet" is expected and shows nothing. */
export const RESTART_GRACE_MS = 3000;
/** How often the restarted stream is asked for during that time. */
export const RESTART_RETRY_MS = 250;
/** A playing stream without a frame for this long, or for three frame intervals if that is longer, is stalled. */
export const STALL_MS = 3000;
/**
 * While the server says the connection is alive (`{"type":"alive"}`, once a second) and the
 * camera sends no frame, the stream is called stalled only after this long: a smart codec
 * sends nothing for 2 to 4 seconds while the picture stands still, and that is not a stall. A
 * camera quiet for longer than any such pause still is one.
 */
export const CAMERA_QUIET_MS = 10_000;
/** The server's "alive" counts for this long. It is sent every second. */
export const ALIVE_FRESH_MS = 2500;
/** Fragments closer together than this are a burst from the server's cache, not the camera's pace. */
const MIN_FRAME_INTERVAL_MS = 20;
/** After a reconnect for silence, a fragment this long after the connection's first one is a new frame. */
const FRESH_AFTER_MS = 500;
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
  if (closeCode === CLOSE_NO_STREAM) {
    return Math.min(MAX_WAIT_FOR_STREAM_MS, Math.max(MIN_WAIT_FOR_STREAM_MS, backoff));
  }
  if (closeCode === CLOSE_GOING_AWAY) return Math.max(MIN_WAIT_FOR_STREAM_MS, backoff);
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

function finite(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

/** The camera's clock in a text message between fragments, or null for anything else. */
function parseClock(data: unknown): number | null {
  if (typeof data !== 'string') return null;
  try {
    const parsed = JSON.parse(data) as { type?: unknown; cameraOffsetMs?: unknown } | null;
    return parsed?.type === 'clock' ? finite(parsed.cameraOffsetMs) : null;
  } catch {
    return null;
  }
}

/**
 * The server's `{"type":"shift","startMs":…}` (Task 73): the camera's timeline was set from the clock again
 * (its timestamps jumped), the server kept this viewer's time continuous, and says where time zero of the media
 * timeline is on its clock now. Null for anything else.
 */
function parseShift(data: unknown): number | null {
  if (typeof data !== 'string') return null;
  try {
    const parsed = JSON.parse(data) as { type?: unknown; startMs?: unknown } | null;
    return parsed?.type === 'shift' ? finite(parsed.startMs) : null;
  } catch {
    return null;
  }
}

/** True for the server's message that the connection is alive though the camera sends no frame. */
function isAlive(data: unknown): boolean {
  if (typeof data !== 'string') return false;
  try {
    return (JSON.parse(data) as { type?: unknown } | null)?.type === 'alive';
  } catch {
    return false;
  }
}

function parseInit(data: unknown): LiveInit | null {
  if (typeof data !== 'string') return null;
  try {
    const parsed: unknown = JSON.parse(data);
    if (!isInit(parsed)) return null;
    const { startMs, cameraOffsetMs, backlogMs } = parsed as {
      startMs?: unknown;
      cameraOffsetMs?: unknown;
      backlogMs?: unknown;
    };
    const backlog = finite(backlogMs);
    return {
      codec: parsed.codec,
      width: parsed.width,
      height: parsed.height,
      startMs: finite(startMs),
      cameraOffsetMs: finite(cameraOffsetMs),
      backlogMs: backlog !== null && backlog >= 0 ? backlog : null,
    };
  } catch {
    return null;
  }
}

export interface LiveStreamOptions {
  url: string;
  /** Counts the bytes that arrive and the connections that were lost (the stats overlay reads it). */
  tally?: NetworkTally;
  createSocket?: (url: string) => WebSocketLike;
  /** The stream's description, at the start of every connection. Return false when it cannot be played. */
  onInit: (init: LiveInit) => boolean;
  /** Every binary message, in order: the init segment, then the fragments. */
  onData: (bytes: ArrayBuffer) => void;
  /** The camera's clock moved, or became known, for this connection (see `LiveInit.cameraOffsetMs`). */
  onClock?: (cameraOffsetMs: number) => void;
  /** Time zero of the media timeline moved on the server's clock (see `parseShift`): the new `startMs`. */
  onShift?: (startMs: number) => void;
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
  /**
   * How long to wait after "no stream yet" (4004), instead of one or two seconds: for a camera
   * that is known to be offline and need not be asked for that often.
   */
  waitForStreamMs?: number;
  /**
   * The time between two frames of this camera, in milliseconds, where it is known before the
   * stream says it (the device list has the frame rate). Without it a camera slower than one
   * frame in three seconds reads as stalled until its second frame has come.
   */
  frameIntervalMs?: number;
}

export class LiveStream {
  private socket: WebSocketLike | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private stableTimer: ReturnType<typeof setTimeout> | null = null;
  private silenceTimer: ReturnType<typeof setTimeout> | null = null;
  private stallTimer: ReturnType<typeof setTimeout> | null = null;
  private lastMediaAt = 0;
  /** When the server last said the connection is alive; null for never on this connection. */
  private lastAliveAt: number | null = null;
  /** The times between the last three fragments, in milliseconds. */
  private intervals: number[] = [];

  /**
   * The camera's pace: the shorter of the last two intervals, so that one long gap (a pause,
   * a stall that ended) is not taken for it. Zero while it is not known.
   */
  private get frameInterval(): number {
    const observed = this.intervals.length === 0 ? 0 : Math.min(...this.intervals);
    return Math.max(this.options.frameIntervalMs ?? 0, observed);
  }

  /**
   * True from a reconnect for silence until frames really arrive again. The server's cache
   * may hand the new connection the same old frame; that picture is not live.
   */
  private afterSilence = false;
  /** When a 4001 was answered by connecting again at once, until a picture came or the grace ran out. */
  private restartedAt: number | null = null;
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
    this.restartedAt = null;
    this.afterSilence = false;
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
    let firstFragmentAt = 0;
    this.lastMediaAt = Date.now();
    this.lastAliveAt = null;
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
      if (!(event.data instanceof ArrayBuffer)) {
        if (isAlive(event.data)) {
          this.lastAliveAt = Date.now();
          return;
        }
        const offset = parseClock(event.data);
        if (offset !== null) {
          this.options.onClock?.(offset);
          return;
        }
        const shifted = parseShift(event.data);
        if (shifted !== null) this.options.onShift?.(shifted);
        return;
      }
      binaryMessages += 1;
      this.options.tally?.bytes(event.data.byteLength);
      const now = Date.now();
      // The frames of the first burst are milliseconds apart; that is not the camera's pace.
      const interval = now - this.lastMediaAt;
      if (binaryMessages > 2 && interval >= MIN_FRAME_INTERVAL_MS) {
        this.intervals = [...this.intervals.slice(-1), interval];
      }
      this.lastMediaAt = now;
      this.options.onData(event.data);
      // `onData` may have failed the stream or stopped it.
      if (this.socket !== socket || binaryMessages < 2) return;
      // The first binary message is the init segment; the second is the first picture.
      if (binaryMessages === 2) {
        this.restartedAt = null;
        this.intervals = [];
        firstFragmentAt = now;
        this.show(this.afterSilence ? 'stalled' : 'playing');
        this.watchStability(socket);
        this.watchStall(socket);
        return;
      }
      if (this.afterSilence) {
        // Still the backlog: what comes with the first fragment is as old as it is.
        if (now - firstFragmentAt <= FRESH_AFTER_MS) return;
        this.afterSilence = false;
      }
      if (this.shown?.[0] === 'stalled') {
        this.show('playing');
        this.watchStall(socket);
      }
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
        if (Date.now() - this.lastMediaAt >= MEDIA_TIMEOUT_MS) {
          // Only a stream that had a picture can come back with a stale one.
          this.afterSilence = this.shown?.[0] === 'playing' || this.shown?.[0] === 'stalled';
          this.retry(socket, null);
        } else {
          this.watchSilence(socket);
        }
      },
      Math.max(0, left),
    );
  }

  /**
   * How long without a frame makes a playing stream stalled: three seconds or three frame
   * intervals, or longer while the server says the connection is alive and only the camera is
   * quiet (CAMERA_QUIET_MS).
   */
  private stallLimit(): number {
    const base = Math.max(STALL_MS, 3 * this.frameInterval);
    const alive = this.lastAliveAt !== null && Date.now() - this.lastAliveAt <= ALIVE_FRESH_MS;
    return alive ? Math.max(base, CAMERA_QUIET_MS) : base;
  }

  /** Says "stalled" when a playing stream has had no frame for too long. One timer, not one per frame. */
  private watchStall(socket: WebSocketLike): void {
    if (this.stallTimer !== null) clearTimeout(this.stallTimer);
    // At most a second ahead, because the limit moves with the server's "alive".
    const wait = Math.min(1000, this.lastMediaAt + this.stallLimit() - Date.now());
    this.stallTimer = setTimeout(
      () => {
        this.stallTimer = null;
        if (this.stopped || this.socket !== socket || this.shown?.[0] !== 'playing') return;
        if (Date.now() - this.lastMediaAt >= this.stallLimit()) {
          this.show('stalled');
        } else {
          this.watchStall(socket);
        }
      },
      Math.max(0, wait),
    );
  }

  private retry(
    socket: WebSocketLike,
    code: number | null,
    report?: [LiveState, string | undefined],
  ): void {
    if (this.stopped || this.socket !== socket) return;
    this.options.tally?.reconnect();
    this.drop();
    if (
      code === CLOSE_NO_STREAM &&
      this.restartedAt !== null &&
      Date.now() - this.restartedAt < RESTART_GRACE_MS
    ) {
      // The stream that just restarted has no keyframe yet. Nothing to say, nothing to count.
      this.reconnectAfter(RESTART_RETRY_MS);
      return;
    }
    this.restartedAt = null;
    const delay =
      code === CLOSE_NO_STREAM && this.options.waitForStreamMs !== undefined
        ? this.options.waitForStreamMs
        : reconnectDelay(this.attempt, code);
    // The stream restarted under a player that plays: the next picture follows the last one.
    const quiet = code === CLOSE_RESTARTED && this.attempt === 0 && this.shown?.[0] === 'playing';
    if (quiet) this.restartedAt = Date.now();
    this.attempt += 1;
    if (report) this.show(...report);
    else if (!quiet) this.show(code === CLOSE_NO_STREAM ? 'waiting' : 'reconnecting');
    this.reconnectAfter(delay);
  }

  private reconnectAfter(delay: number): void {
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
    if (this.stallTimer !== null) clearTimeout(this.stallTimer);
    this.stableTimer = null;
    this.silenceTimer = null;
    this.stallTimer = null;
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
