/*
 * One live picture: a reconnecting stream (liveStream.ts) played through a media source
 * (mse.ts), and the hand-over (handOver.ts) whenever another connection takes over the
 * picture. This is everything a tile does that is not drawing, in plain TypeScript against
 * small interfaces, so it is tested with stand-ins for the socket, the media source and the
 * video element (livePlayer.test.ts).
 *
 * Every connection gets a new media source, because its MP4 timeline starts at zero again.
 * A new media source means a video element that shows nothing until its first frame is
 * decoded. So a tile has two stacked video elements: the next connection is prepared in the
 * one behind, and the two change places (`onFront`) when the hand-over says so. Two kinds of
 * next connection use the element behind:
 *
 * - a reconnect of the stream on screen (a camera restart, a viewer that was too slow);
 * - another stream of the same camera (`switchTo`, `prepare`): main for a tile that was on
 *   sub, or the other way. The stream on screen keeps playing until the other one is lined
 *   up with it; if the other one cannot be played, or is not there in time, the picture stays
 *   on the stream it was on and `onSwitchFailed` says why.
 *
 * When both connections say where their time zero is on the server's clock, the hand-over
 * lines the next picture up with the one on screen and changes places without a blank frame
 * and without a step back. Each stream's timeline is anchored apart on the server, so where
 * both connections also know the camera's clock (and the two agree within
 * CLOCK_AGREEMENT_MS, which a camera that keeps one clock does), they are lined up on that. A server that does not say it gets what Task 33 did: the two change
 * places when the next element has its first picture (`loadeddata`).
 *
 * With nothing on screen there is nothing to line up with, and the server's first burst starts
 * at a keyframe that may be a whole group of pictures old. So the first picture is the live
 * moment: where the burst ends (`backlogMs`), less the live edge, decoded out of sight from that
 * keyframe (`MsePlayer`'s `startAt`); never the old keyframe shown as live and then a jump
 * (Task 37). A big stream with a long group of pictures takes long to decode that far; a
 * `leadIn` (the camera's sub stream) is shown first then, and the stream asked for takes over
 * from it by the hand-over.
 */
import { canPlay, mimeType } from './codecs';
import type { ColdStarts } from './coldStarts';
import { HandOver, type FramedVideo } from './handOver';
import { LiveStream, type LiveInit, type LiveState, type WebSocketLike } from './liveStream';
import { LIVE_EDGE_SECONDS, MsePlayer, type MediaSourceClass } from './mse';

/**
 * A switch to another stream without a decoded picture by then is said to be slow
 * (`onSwitchFailed` with `slow`): it goes on, and the picture on screen plays on meanwhile.
 */
export const SWITCH_START_MS = 3000;
/**
 * How long a switch may take in all, lining up included, before it is given up (`timeout`). A
 * long group of pictures decoded beside other cameras on a busy page takes seconds, and a view
 * asked for main is for main (owner ruling 2026-10-16): about 30 s.
 */
export const SWITCH_LIMIT_MS = 30_000;
/**
 * Two streams whose offsets from the camera's clock differ by more than this are not taken to
 * share one clock (a camera that sends no time, or a wrong one, in its sender reports): they
 * are lined up on the server's clock instead.
 */
export const CLOCK_AGREEMENT_MS = 1000;
/** A stream prepared and never asked for is let go after this long. */
export const PREPARE_IDLE_MS = 15_000;
/**
 * The picture that was in front is released this long after the change of places, not at
 * once: the change is a re-render of the tile, and an element emptied before the other one is
 * in front shows a blank frame (measured in Chrome 155: one frame at every change).
 */
export const RETIRE_MS = 250;
/**
 * A first picture is moved to the live moment when that skips at least this much of the burst
 * (see `LiveInit.backlogMs`); a burst shorter than the live edge plus this starts at its keyframe.
 */
export const FIRST_PICTURE_SKIP_SECONDS = 0.05;
/**
 * A lead-in without a picture after this long is given up and the stream asked for starts by
 * itself. Measured: a sub lead-in shows in 27-76 ms median, 156 ms at most (Task 37).
 */
export const LEAD_IN_LIMIT_MS = 1000;
/**
 * How long a picture that took over after a switch is kept patient (see `settle`): it may stall
 * while the decoder settles after the switch, and is to catch up by speed then, not jump while
 * live (Task 49: jumps of 3.6 s while live were measured there under load).
 */
export const SETTLE_MS = 10_000;

/** Why a switch to another stream gave up. */
/**
 * Why a switch to another stream gave up, or (`slow`) why it has not happened yet: the stream
 * on screen was held as long as a picture may stand still and now plays on, while the other one
 * is still being decoded. A slow switch goes on, and takes over when it can.
 */
export type SwitchFailure =
  'unsupported' | 'unavailable' | 'unreachable' | 'failed' | 'timeout' | 'slow';

export interface LivePlayerOptions {
  /** The WebSocket address of the stream to start with. */
  url: string;
  /** The tile's two video elements. Both muted, or a browser will not let them start. */
  videos: readonly [FramedVideo, FramedVideo];
  /** `MediaSource` or its like; null where the browser has none. */
  mediaSource: MediaSourceClass | null;
  /**
   * The stream's codec when it is known before connecting (the device list has it once the
   * stream was measured). A codec this device cannot decode then never opens a socket.
   */
  codec?: string | null;
  createSocket?: (url: string) => WebSocketLike;
  /** See `LiveStreamOptions.checkSession`. */
  checkSession?: () => Promise<boolean>;
  /** See `LiveStreamOptions.waitForStreamMs`. */
  waitForStreamMs?: number;
  /** See `LiveStreamOptions.frameIntervalMs`. */
  frameIntervalMs?: number;
  /** The state of the stream whose picture is shown, when it changes. For `unsupported` the detail is the codec, if known. */
  onState: (state: LiveState, detail?: string) => void;
  /** Which of the two videos holds the picture to show. */
  onFront: (index: 0 | 1) => void;
  /** The address whose picture is shown, when it changes. */
  onShowing?: (url: string) => void;
  /** A switch to `url` gave up; the picture stays where it was. For `unsupported` the detail is the codec. */
  onSwitchFailed?: (url: string, reason: SwitchFailure, detail?: string) => void;
  /**
   * Another stream of the camera to show first, while `url` has nothing on screen to hand over
   * from: the sub stream of a camera opened large on main. Small, it is decoded to the live
   * moment at once; `url` then takes over from it by the hand-over, as from any picture on
   * screen. A lead-in that has no picture to show is given up, and `url` starts by itself.
   */
  leadIn?: { url: string; codec: string | null };
  /**
   * The element `index` is to be hidden (true) while its first picture is decoded up to the live
   * moment, and shown again (false). Without it the element stays as it is.
   */
  onHidden?: (index: 0 | 1, hidden: boolean) => void;
  /**
   * Turns for decoding a first picture, shared by the page's tiles (coldStarts.ts); `order` is
   * this tile's place among them. Without it every first picture is decoded at once.
   */
  coldStarts?: ColdStarts | null;
  order?: number;
  /**
   * Ask the camera for a keyframe for a start with nothing on screen too, not only for a switch
   * (see `KEYFRAME_QUERY`).
   */
  askKeyframeCold?: boolean;
}

/**
 * Added to a stream's address when the camera is to be asked for a keyframe for this connection
 * (ONVIF SetSynchronizationPoint, sent by the control host where the camera takes it). The media
 * core then starts the connection at that keyframe if it comes within a second, instead of at the
 * cached one, which may be a whole group of pictures old and takes that long to decode. Asked for
 * every stream a picture hands over to (a switch, a prepared stream, a reconnect behind the
 * picture): decoded out of sight while another picture plays, the wait costs nothing on screen.
 */
export const KEYFRAME_QUERY = 'keyframe=1';

/** `url` with KEYFRAME_QUERY. */
export function askingKeyframe(url: string): string {
  return url + (url.includes('?') ? '&' : '?') + KEYFRAME_QUERY;
}

/** One stream: its address and its connection, which reconnects by itself. */
interface Line {
  url: string;
  stream: LiveStream;
  /** The last state it said. */
  state: [LiveState, string | undefined] | null;
}

interface Attached {
  player: MsePlayer;
  index: 0 | 1;
  line: Line;
  startMs: number | null;
  /** How far the camera's clock is from `startMs`'s, for this connection; null while unknown. */
  cameraOffsetMs: number | null;
  handOver: HandOver | null;
  /** Removes a `loadeddata` listener of the hand-over without times. */
  forget: (() => void) | null;
  loaded: boolean;
  /** Removes the listeners that wait for a lead-in's first picture. */
  unwatch: (() => void) | null;
  /**
   * A first picture started at the live moment (`startAt`) that is not live yet: hidden while it
   * is decoded, then behind its edge until its player has caught up. Said as "catchingUp".
   */
  catchingUp: boolean;
  /** Its player has caught up (`MsePlayer.onCaughtUp`); its element may still be hidden. */
  caughtUp: boolean;
  /** Its element is hidden (`onHidden`). */
  hidden: boolean;
  /** While it took over after a switch and is kept patient: the timer that ends that (`settle`). */
  settling: ReturnType<typeof setTimeout> | null;
  /** SETTLE_MS have passed since it took over: patient no more once caught up. */
  settled: boolean;
}

export class LivePlayer {
  /** The stream whose picture shows (or will, as the first one). */
  private shown: Line | null = null;
  /** A stream being switched to, or prepared. */
  private incoming: Line | null = null;
  private committed = false;
  /** True when the shown stream was stopped because a switch needed the element behind. */
  private shownHalted = false;
  /** The player whose picture shows. */
  private current: Attached | null = null;
  /** The player behind `current`: a reconnect of the shown stream, or the incoming stream. */
  private next: Attached | null = null;
  private timers: ReturnType<typeof setTimeout>[] = [];
  /** The player that was in front, until RETIRE_MS after the change of places. */
  private retired: { player: MsePlayer; timer: ReturnType<typeof setTimeout> } | null = null;
  /** Where the playhead was when a stream last asked whether the picture moves, by line. */
  private marks = new WeakMap<Line, number>();
  /** While a lead-in is shown first: the stream it leads to, switched to at its first picture. */
  private leadingTo: { url: string; codec: string | null } | null = null;
  private leadInTimer: ReturnType<typeof setTimeout> | null = null;
  /** The switch already said to be slow, so that it is said once. */
  private saidSlow: Line | null = null;

  constructor(private readonly options: LivePlayerOptions) {}

  /** The address whose picture shows, or that is starting. */
  get showing(): string | null {
    return this.shown?.url ?? null;
  }

  start(): void {
    this.startWith(true);
  }

  /** `leadIn: false` starts on the stream asked for, this once: a lead-in was given up. */
  private startWith(leadIn: boolean): void {
    this.stop();
    const { mediaSource, codec, onState } = this.options;
    if (mediaSource === null) {
      onState('unsupported');
      return;
    }
    if (typeof codec === 'string' && !canPlay(codec, mediaSource)) {
      onState('unsupported', codec);
      return;
    }
    const lead = leadIn ? this.options.leadIn : undefined;
    const first =
      lead !== undefined &&
      lead.url !== this.options.url &&
      (lead.codec === null || canPlay(lead.codec, mediaSource))
        ? lead.url
        : this.options.url;
    if (first !== this.options.url) {
      this.leadingTo = { url: this.options.url, codec: codec ?? null };
      // A lead-in is for speed: one that has not even described its stream by then is given
      // up. One whose media flows is kept until its picture or its failure: it may be decoding
      // a long group of pictures out of sight, beside others, and main from nothing is slower.
      this.leadInTimer = setTimeout(() => {
        this.leadInTimer = null;
        if (this.leadingTo === null || this.current !== null) return;
        this.startWith(false);
      }, LEAD_IN_LIMIT_MS);
    }
    this.shown = this.line(first, this.options.askKeyframeCold === true);
    this.options.onShowing?.(first);
    this.shown.stream.start();
  }

  /** Closes every socket and releases both video elements and every media source. */
  stop(): void {
    this.leadingTo = null;
    if (this.leadInTimer !== null) clearTimeout(this.leadInTimer);
    this.leadInTimer = null;
    // Nothing comes back: a stream stopped for a switch stays stopped.
    this.shownHalted = false;
    this.dropIncoming();
    this.shown?.stream.stop();
    this.shown = null;
    this.shownHalted = false;
    this.release();
  }

  /**
   * Shows another stream of the camera, with a hand-over: the picture on screen stays until
   * the other one is lined up with it. `codec`, where known, spares a socket for a stream
   * this device cannot play. The address on screen cancels a switch that has not happened.
   */
  switchTo(url: string, codec: string | null = null): void {
    if (this.leadingTo !== null) {
      // The lead-in is up, or coming: it hands over to that stream itself. Another one is
      // asked for directly, from the lead-in's picture if there is one.
      if (url === this.leadingTo.url) return;
      this.leadingTo = null;
    }
    if (this.shown === null || this.current === null) {
      // Nothing on screen to keep: start over on the other stream.
      this.options.url = url;
      this.options.codec = codec;
      this.start();
      return;
    }
    if (url === this.shown.url) {
      this.dropIncoming();
      return;
    }
    if (this.incoming?.url === url) {
      if (!this.committed) this.commit();
      return;
    }
    this.begin(url, codec, true);
  }

  /**
   * Opens another stream out of sight, so that a switch to it soon after is quick. It is let
   * go by `cancelPrepared`, by a switch elsewhere, or after PREPARE_IDLE_MS.
   */
  prepare(url: string, codec: string | null = null): void {
    if (this.shown === null || this.current === null || this.committed) return;
    if (url === this.shown.url || this.incoming?.url === url) return;
    this.begin(url, codec, false);
  }

  /** Lets go of a stream that was prepared and not switched to. */
  cancelPrepared(): void {
    if (this.incoming !== null && !this.committed) this.dropIncoming();
  }

  /** A stream to connect to; `ask`: with the camera asked for a keyframe (`KEYFRAME_QUERY`). */
  private line(url: string, ask: boolean): Line {
    const line: Line = {
      url,
      state: null,
      stream: new LiveStream({
        url: ask ? askingKeyframe(url) : url,
        createSocket: this.options.createSocket,
        checkSession: this.options.checkSession,
        waitForStreamMs: this.options.waitForStreamMs,
        frameIntervalMs: this.options.frameIntervalMs,
        onInit: (init) => this.described(line, init),
        onData: (bytes) => {
          const fed = this.fed(line);
          fed?.player.append(bytes);
          fed?.handOver?.poke();
        },
        onClock: (cameraOffsetMs) => {
          const fed = this.fed(line);
          if (fed) fed.cameraOffsetMs = cameraOffsetMs;
        },
        isPlaying: () => this.moved(line),
        onState: (state, detail) => {
          line.state = [state, detail];
          this.stated(line, state, detail);
        },
      }),
    };
    return line;
  }

  private begin(url: string, codec: string | null, committed: boolean): void {
    this.dropIncoming();
    const Source = this.options.mediaSource;
    if (Source === null) return;
    if (codec !== null && !canPlay(codec, Source)) {
      if (committed) this.options.onSwitchFailed?.(url, 'unsupported', codec);
      return;
    }
    // A reconnect of the stream on screen that has no picture yet gives up its element, and
    // the stream on screen stops: its last picture stays until the other one takes over.
    if (this.next !== null && this.next.line === this.shown) {
      this.dropNext();
      this.haltShown();
    }
    this.incoming = this.line(url, true);
    this.committed = false;
    if (committed) this.commit();
    else {
      this.timers.push(
        setTimeout(() => {
          this.cancelPrepared();
        }, PREPARE_IDLE_MS),
      );
    }
    this.incoming.stream.start();
  }

  private commit(): void {
    const line = this.incoming;
    if (line === null) return;
    this.committed = true;
    // While the other stream is decoded behind it, the picture on screen never jumps (mse.ts).
    this.current?.player.keepPatient(true);
    this.clearTimers();
    this.timers.push(
      setTimeout(() => {
        if (this.incoming === line && !(this.next?.line === line && this.next.loaded)) {
          this.slow(line);
        }
      }, SWITCH_START_MS),
      setTimeout(() => {
        if (this.incoming === line) this.giveUp(line, 'timeout');
      }, SWITCH_LIMIT_MS),
    );
    const next = this.next?.line === line ? this.next : null;
    if (next?.handOver) next.handOver.commit();
    else if (next?.loaded) this.swap(next);
  }

  private stated(line: Line, state: LiveState, detail: string | undefined): void {
    if (line === this.incoming) {
      // Before its picture is shown, a stream that cannot be had is given up on.
      const reason: SwitchFailure | null =
        state === 'unsupported'
          ? 'unsupported'
          : state === 'waiting'
            ? 'unavailable'
            : state === 'reconnecting' || state === 'signedOut'
              ? 'unreachable'
              : state === 'failed'
                ? 'failed'
                : null;
      if (reason !== null) this.giveUp(line, reason, detail);
      return;
    }
    if (line !== this.shown) return;
    if (
      this.leadingTo !== null &&
      (state === 'waiting' ||
        state === 'reconnecting' ||
        state === 'failed' ||
        state === 'unsupported')
    ) {
      // A lead-in without a picture: the stream asked for starts by itself instead, this once.
      this.startWith(false);
      return;
    }
    // Final states: nothing will play here until the tile is started again.
    if (state === 'unsupported' || state === 'signedOut') {
      this.dropIncoming();
      this.release();
    }
    // A picture not live yet is not called live (see `Attached.catchingUp`).
    if (state === 'playing' && this.current?.line === line && this.current.catchingUp) {
      this.options.onState('catchingUp');
      return;
    }
    this.options.onState(state, detail);
  }

  /** A first picture that was catching up is live now: hidden no more, and at its edge. */
  private settleCatchUp(attached: Attached): void {
    if (!attached.catchingUp || !attached.caughtUp || attached.hidden) return;
    attached.catchingUp = false;
    const said = attached.line.state;
    if (this.current === attached && said?.[0] === 'playing') this.options.onState(...said);
  }

  /** A committed switch is slow: said once per switch, and it goes on. */
  private slow(line: Line): void {
    if (line !== this.incoming || !this.committed || this.saidSlow === line) return;
    this.saidSlow = line;
    this.options.onSwitchFailed?.(line.url, 'slow');
  }

  /** A switch failed: let the other stream go, and keep (or bring back) the one on screen. */
  private giveUp(line: Line, reason: SwitchFailure, detail?: string): void {
    if (line !== this.incoming) return;
    const told = this.committed;
    this.dropIncoming();
    if (told) this.options.onSwitchFailed?.(line.url, reason, detail);
  }

  /** A connection described its stream: give it a player of its own, behind the picture. */
  private described(line: Line, init: LiveInit): boolean {
    const Source = this.options.mediaSource;
    if (Source === null || !canPlay(init.codec, Source)) return false;
    if (line === this.shown && this.incoming !== null) {
      // The stream on screen reconnected while another one is coming: the element behind is
      // the other one's. The picture on screen stays as it is until the other one takes over.
      this.haltShown();
      return true;
    }
    if (line !== this.shown && line !== this.incoming) return false;
    // A connection that ended before its picture was shown: its player never showed anything.
    this.dropNext();

    const index = this.current ? (this.current.index === 0 ? 1 : 0) : 0;
    const video = this.options.videos[index];
    // The element behind may still hold the picture before the last change of places.
    this.stopRetired();
    // Nothing on screen: the first picture is the live moment, not the burst's keyframe, which
    // may be a group of pictures old. With something on screen the hand-over lines it up.
    const cold = this.current === null;
    const ahead = init.backlogMs === null ? 0 : init.backlogMs / 1000 - LIVE_EDGE_SECONDS;
    const startAt = cold && ahead >= FIRST_PICTURE_SKIP_SECONDS ? ahead : undefined;
    const turns = this.options.coldStarts ?? null;
    const order = this.options.order ?? 0;
    const player = new MsePlayer(video, Source, {
      live: true,
      steered: !cold,
      startAt,
      takeTurn: turns === null ? undefined : (go) => turns.take(go, order),
      // Called only once `attached`, below, exists: after its first frames are in.
      onCaughtUp: () => {
        attached.caughtUp = true;
        if (attached.settled) player.keepPatient(false);
        this.settleCatchUp(attached);
      },
      // A picture kept patient during a slow switch fell behind: not live until it caught up.
      onCatchingUp: () => {
        attached.catchingUp = true;
        attached.caughtUp = false;
        if (this.current === attached && attached.line.state?.[0] === 'playing') {
          this.options.onState('catchingUp');
        }
      },
      onFailed: (reason) => {
        // Only the player being fed can fail the stream; an old picture left standing cannot.
        if (this.fed(line)?.player === player) line.stream.fail(reason);
      },
    });
    const attached: Attached = {
      player,
      index,
      line,
      startMs: init.startMs,
      cameraOffsetMs: init.cameraOffsetMs,
      handOver: null,
      forget: null,
      loaded: false,
      unwatch: null,
      catchingUp: startAt !== undefined,
      caughtUp: false,
      hidden: false,
      settling: null,
      settled: false,
    };
    this.marks.set(line, 0);
    void player.start(mimeType(init.codec));

    const current = this.current;
    if (current === null) {
      this.current = attached;
      this.options.onFront(index);
      this.watchFirstPicture(attached, video, startAt !== undefined);
      return true;
    }
    this.next = attached;
    const onLoaded = () => {
      attached.loaded = true;
      if (attached.handOver === null && (line === this.shown || this.committed))
        this.swap(attached);
    };
    video.addEventListener('loadeddata', onLoaded);
    attached.forget = () => {
      video.removeEventListener('loadeddata', onLoaded);
      attached.forget = null;
    };
    if (current.startMs !== null && init.startMs !== null) {
      // On the camera's clock where both know it and agree; on the server's otherwise.
      const offsets =
        current.cameraOffsetMs !== null &&
        init.cameraOffsetMs !== null &&
        Math.abs(current.cameraOffsetMs - init.cameraOffsetMs) <= CLOCK_AGREEMENT_MS
          ? [current.cameraOffsetMs, init.cameraOffsetMs]
          : [0, 0];
      attached.handOver = new HandOver({
        front: {
          video: this.options.videos[current.index],
          player: current.player,
          startMs: current.startMs + (offsets[0] ?? 0),
        },
        next: { video, player, startMs: init.startMs + (offsets[1] ?? 0) },
        committed: line === this.shown || this.committed,
        // A reconnect: the connection before it is over. A switch: the stream on screen plays on.
        frontFed: line !== this.shown && !this.shownHalted,
        onReady: () => {
          this.swap(attached);
        },
        onOverdue: () => {
          this.slow(line);
          // The picture on screen was held, and is behind: catching up until it is live again.
          const front = this.current;
          if (front?.player.catchingUp === true) {
            front.catchingUp = true;
            front.caughtUp = false;
            if (front.line.state?.[0] === 'playing') this.options.onState('catchingUp');
          }
        },
      });
    }
    return true;
  }

  /**
   * Until the first picture is decoded at the live moment the element is hidden (`onHidden`):
   * Chrome now and then draws the burst's keyframe while it decodes towards that moment (seen
   * in 1 of 144 tiles of nine opening together at a 15 s GOP). Then a lead-in hands over to the
   * stream asked for.
   */
  private watchFirstPicture(attached: Attached, video: FramedVideo, hide: boolean): void {
    if (this.leadingTo === null && !hide) return;
    const { index } = attached;
    if (hide) {
      attached.hidden = true;
      this.options.onHidden?.(index, true);
    }
    const check = () => {
      if (video.readyState < 2 || video.seeking) return;
      attached.unwatch?.();
      if (this.current !== attached) return;
      const to = this.leadingTo;
      if (to !== null && attached.line === this.shown) {
        // The lead-in has its picture: the stream asked for takes over from it.
        this.leadingTo = null;
        this.switchTo(to.url, to.codec);
      }
    };
    video.addEventListener('loadeddata', check);
    video.addEventListener('seeked', check);
    attached.unwatch = () => {
      video.removeEventListener('loadeddata', check);
      video.removeEventListener('seeked', check);
      attached.unwatch = null;
      if (!hide) return;
      attached.hidden = false;
      this.options.onHidden?.(index, false);
      this.settleCatchUp(attached);
    };
  }

  /** The next picture takes the place of the one on screen. */
  private swap(attached: Attached): void {
    if (this.next !== attached) return;
    attached.forget?.();
    // A hand-over that held the front too long changed places without lining up: the new
    // picture is behind its edge, and is not called live until it has caught up.
    const overdue = attached.handOver?.isOverdue === true;
    attached.handOver?.cancel();
    attached.handOver = null;
    const old = this.current;
    old?.unwatch?.();
    this.unsettle(old);
    this.current = attached;
    this.next = null;
    // Gently: it plays on from where it was lined up, and catches up with its edge by speed.
    // After an overdue hand-over patiently: it may be seconds behind, and is never to jump while
    // said to be live (see MsePlayer's PATIENT_RATE).
    attached.player.steer(false, true, overdue);
    if (overdue && attached.player.markCatchingUp()) {
      attached.catchingUp = true;
      attached.caughtUp = false;
    }
    this.options.onFront(attached.index);
    if (old) this.retire(old.player);
    // The picture that took over after a switch stays patient a while: it may stall as the
    // decoder settles, and must not jump while it is said to be live (see `settle`).
    if (attached.line === this.incoming) this.settle(attached);
    if (attached.line === this.incoming) {
      this.clearTimers();
      this.shown?.stream.stop();
      this.shown = attached.line;
      this.incoming = null;
      this.committed = false;
      this.saidSlow = null;
      this.shownHalted = false;
      this.options.onShowing?.(attached.line.url);
      const said = attached.line.state;
      if (said?.[0] === 'playing' && attached.catchingUp) this.options.onState('catchingUp');
      else if (said) this.options.onState(said[0], said[1]);
    }
  }

  /**
   * A picture that took over after a switch is kept patient (mse.ts, `keepPatient`) for
   * SETTLE_MS, and after that until it has caught up, if it is catching up then: right after a
   * long group of pictures was decoded beside the picture before, it stalls now and then.
   */
  private settle(attached: Attached): void {
    attached.player.keepPatient(true);
    if (attached.settling !== null) clearTimeout(attached.settling);
    attached.settling = setTimeout(() => {
      attached.settling = null;
      attached.settled = true;
      if (!attached.player.catchingUp) attached.player.keepPatient(false);
    }, SETTLE_MS);
  }

  /** The stream on screen stops; its last picture stays until the incoming one takes over. */
  private haltShown(): void {
    if (this.shown === null || this.shownHalted) return;
    this.shownHalted = true;
    this.shown.stream.stop();
    if (this.next !== null && this.next.line === this.incoming) this.next.handOver?.frontStopped();
  }

  private fed(line: Line): Attached | null {
    if (this.next?.line === line) return this.next;
    if (this.current?.line === line) return this.current;
    return null;
  }

  private moved(line: Line): boolean {
    const fed = this.fed(line);
    if (!fed || fed.player.failed !== null) return false;
    const at = this.options.videos[fed.index].currentTime;
    const moved = at > (this.marks.get(line) ?? 0);
    this.marks.set(line, at);
    return moved;
  }

  private dropIncoming(): void {
    const line = this.incoming;
    if (line === null) return;
    this.clearTimers();
    this.incoming = null;
    this.committed = false;
    this.saidSlow = null;
    this.current?.player.keepPatient(false);
    line.stream.stop();
    if (this.next?.line === line) this.dropNext();
    if (this.shownHalted && this.shown !== null) {
      // The stream on screen was stopped for the other one: it comes back, behind its last picture.
      this.shownHalted = false;
      this.shown.stream.start();
    }
  }

  private retire(player: MsePlayer): void {
    this.stopRetired();
    this.retired = {
      player,
      timer: setTimeout(() => {
        this.stopRetired();
      }, RETIRE_MS),
    };
  }

  private stopRetired(): void {
    if (this.retired === null) return;
    clearTimeout(this.retired.timer);
    this.retired.player.stop();
    this.retired = null;
  }

  private dropNext(): void {
    const next = this.next;
    if (next === null) return;
    next.forget?.();
    next.handOver?.cancel();
    next.player.stop();
    this.next = null;
  }

  private clearTimers(): void {
    for (const timer of this.timers) clearTimeout(timer);
    this.timers = [];
  }

  private release(): void {
    this.stopRetired();
    this.dropNext();
    this.current?.unwatch?.();
    this.unsettle(this.current);
    this.current?.player.stop();
    this.current = null;
  }

  private unsettle(attached: Attached | null): void {
    if (attached?.settling == null) return;
    clearTimeout(attached.settling);
    attached.settling = null;
  }
}
