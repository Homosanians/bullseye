import { useContext, useEffect, useRef } from 'react';
import { type Connection, ConnectionContext } from '../api/connection';
import { sessionLost } from '../api/sessionLost';
import { isAutotrackChange, isBoxEvent } from '../api/shapes';
import type { BoxEventModel, RecordingChange } from '../api/types';
import { forgetFollowWords, noteAutotrack } from '../screens/ptz/followWords';
import { noteRecording } from '../screens/recordingWords';
import { LiveSocketContext } from '../video/context';
import type { WebSocketLike } from '../video/liveStream';

/** The close code of a socket whose session ended (see `MEDIA_ROUTES` in types.ts). */
const CLOSE_SESSION_ENDED = 4401;

/** The closes of a socket whose server went away: going away (1001), no close at all (1006), a restart (1012). */
const BOX_GONE_CODES: ReadonlySet<number> = new Set([1001, 1006, 1012]);

const FIRST_DELAY_MS = 500;
const MAX_DELAY_MS = 5000;

type CreateSocket = (url: string) => WebSocketLike;

interface Listener {
  onEvent: (event: BoxEventModel) => void;
  onResync: () => void;
  onRecording: (change: RecordingChange) => void;
  connection: Connection | null;
}

const browserSocket: CreateSocket = (address) => new WebSocket(address) as WebSocketLike;

/**
 * How long the events socket may say nothing before it is taken for dead (half-open: the network
 * went without a close). The server sends `{"type":"heartbeat"}` every 20 s (`EventsApi.StreamHeartbeat`).
 */
export const EVENTS_SILENCE_MS = 45_000;

/**
 * One events socket for every view of the page that listens: each message is
 * read once and handed to every listener, and when the socket comes back after a drop every
 * listener is told to read again what came meanwhile. It opens with its first listener and closes
 * with its last; it reconnects with a growing wait. A socket silent for `EVENTS_SILENCE_MS` is
 * dropped and opened again. A session that ended (4401) goes through the session flow, and the
 * socket opens again once the session gate says it is good (`sessionLost.restored`).
 */
class EventChannel {
  private readonly listeners = new Set<Listener>();
  private socket: WebSocketLike | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private silence: ReturnType<typeof setTimeout> | null = null;
  private waitingForSession: (() => void) | null = null;
  private failures = 0;
  private dropped = false;
  private stopped = true;

  constructor(
    private readonly url: string,
    private readonly create: CreateSocket,
    private readonly forget: () => void,
  ) {}

  join(listener: Listener): () => void {
    this.listeners.add(listener);
    if (this.stopped) {
      this.stopped = false;
      this.connect();
    }
    return () => {
      this.listeners.delete(listener);
      if (this.listeners.size === 0) this.stop();
    };
  }

  private report(state: 'reached' | 'unreachable'): void {
    const told = new Set<Connection>();
    for (const { connection } of this.listeners) {
      if (connection === null || told.has(connection)) continue;
      told.add(connection);
      connection.report(state);
    }
  }

  private clearTimers(): void {
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
    if (this.silence !== null) clearTimeout(this.silence);
    this.silence = null;
    this.waitingForSession?.();
    this.waitingForSession = null;
  }

  private stop(): void {
    this.stopped = true;
    this.clearTimers();
    this.socket?.close();
    this.socket = null;
    this.failures = 0;
    this.dropped = false;
    this.forget();
  }

  /** Heard from the server: the socket is alive for another `EVENTS_SILENCE_MS`. */
  private heard(opened: WebSocketLike): void {
    if (this.silence !== null) clearTimeout(this.silence);
    this.silence = setTimeout(() => {
      this.silence = null;
      if (this.stopped || this.socket !== opened) return;
      // Half-open: nothing came, not even the heartbeat. Dropped like a close of the network.
      this.socket = null;
      opened.close();
      this.lost(true, 1006);
    }, EVENTS_SILENCE_MS);
  }

  /** The socket closed or went silent: connect again after a growing wait, or after the session. */
  private lost(wasOpen: boolean, code: number): void {
    if (this.silence !== null) clearTimeout(this.silence);
    this.silence = null;
    this.dropped = true;
    if (code === CLOSE_SESSION_ENDED) {
      // Connecting again would be refused until the session is good: the session check says what
      // the user sees, and says when it is good again.
      this.waitingForSession = sessionLost.onRestored(() => {
        this.waitingForSession?.();
        this.waitingForSession = null;
        if (!this.stopped && this.socket === null && this.timer === null) this.connect();
      });
      sessionLost.raise();
      return;
    }
    // An open socket the server dropped (it stops, restarts, or the network went): the app
    // reconnects (api/connection.ts). A close the server chose, as 4002, is an answer of it.
    if (wasOpen && BOX_GONE_CODES.has(code)) this.report('unreachable');
    // 4002 (too slow) and any other close alike: connect again after a growing wait.
    const delay = Math.min(FIRST_DELAY_MS * 2 ** this.failures, MAX_DELAY_MS);
    this.failures += 1;
    this.timer = setTimeout(() => {
      this.timer = null;
      if (!this.stopped) this.connect();
    }, delay);
  }

  private connect(): void {
    const opened = this.create(this.url);
    this.socket = opened;
    let wasOpen = false;
    opened.onopen = () => {
      if (this.stopped || this.socket !== opened) return;
      wasOpen = true;
      this.heard(opened);
      this.report('reached');
      this.failures = 0;
      if (this.dropped) {
        this.dropped = false;
        // A follow's end said while the socket was down would leave its badge on: what was said is forgotten.
        forgetFollowWords();
        for (const listener of [...this.listeners]) listener.onResync();
      }
    };
    opened.onmessage = (message) => {
      if (this.stopped || this.socket !== opened) return;
      // Any message, the heartbeat too, says the socket is alive.
      this.heard(opened);
      if (typeof message.data !== 'string') return;
      let parsed: unknown;
      try {
        parsed = JSON.parse(message.data);
      } catch {
        return;
      }
      if (typeof parsed !== 'object' || parsed === null || !('type' in parsed)) return;
      if (parsed.type === 'event' && 'event' in parsed && isBoxEvent(parsed.event)) {
        const event = parsed.event;
        for (const listener of [...this.listeners]) listener.onEvent(event);
      } else if (
        parsed.type === 'recording' &&
        'recording' in parsed &&
        isRecordingChange(parsed.recording)
      ) {
        // The page's word of each camera's recording (recordingWords.ts), kept once per message.
        noteRecording(parsed.recording);
        const change = parsed.recording;
        for (const listener of [...this.listeners]) listener.onRecording(change);
      } else if (
        parsed.type === 'autotrack' &&
        'autotrack' in parsed &&
        isAutotrackChange(parsed.autotrack)
      ) {
        // The page's word of each camera's follow, for the Following badge (ptz/followWords.ts).
        noteAutotrack(parsed.autotrack);
      }
      // `heartbeat` (and any type this page does not know) is no news for the views.
    };
    opened.onclose = ({ code }) => {
      if (this.stopped || this.socket !== opened) return;
      this.socket = null;
      this.lost(wasOpen, code);
    };
  }
}
/** The channels of the page, by how their socket is made (a test's fake, or the browser's) and its address. */
const channels = new Map<CreateSocket, Map<string, EventChannel>>();

function channelOf(url: string, create: CreateSocket): EventChannel {
  let byUrl = channels.get(create);
  if (byUrl === undefined) {
    byUrl = new Map();
    channels.set(create, byUrl);
  }
  let channel = byUrl.get(url);
  if (channel === undefined) {
    const made = new EventChannel(url, create, () => {
      byUrl.delete(url);
      if (byUrl.size === 0) channels.delete(create);
    });
    byUrl.set(url, made);
    channel = made;
  }
  return channel;
}

/** A recording message the app can read: anything else is ignored, as a type it does not know is. */
function isRecordingChange(value: unknown): value is RecordingChange {
  if (typeof value !== 'object' || value === null) return false;
  const change = value as Record<string, unknown>;
  return (
    typeof change.cameraId === 'string' &&
    (change.role === 'main' || change.role === 'sub') &&
    (change.state === 'started' || change.state === 'stopped') &&
    typeof change.at === 'string'
  );
}

/**
 * The page's one events socket while `enabled`: `onEvent` for every event message, `onResync`
 * when the socket came back after a drop (events may have been missed). Event views do not call
 * this: they use `useLiveEventQuery` (events/liveEvents.ts), which also reads their events.
 */
export function useEventStream(
  enabled: boolean,
  url: string,
  onEvent: (event: BoxEventModel) => void,
  onResync: () => void,
  onRecording?: (change: RecordingChange) => void,
) {
  const factory = useContext(LiveSocketContext);
  const connection = useContext(ConnectionContext);
  const latest = useRef({ onEvent, onResync, onRecording });
  useEffect(() => {
    latest.current = { onEvent, onResync, onRecording };
  });

  useEffect(() => {
    if (!enabled) return;
    const channel = channelOf(url, factory ?? browserSocket);
    // A channel that is gone (its last listener left) is made again by the next one.
    return channel.join({
      onEvent: (event) => {
        latest.current.onEvent(event);
      },
      onResync: () => {
        latest.current.onResync();
      },
      onRecording: (change) => {
        latest.current.onRecording?.(change);
      },
      connection,
    });
  }, [enabled, url, factory, connection]);
}
