/*
 * Media Source Extensions with a queue in front. A source buffer takes one operation at a
 * time and says when it is done; everything here (appends, an offset, a change of type, a
 * removal) waits its turn. The same class plays live streams and recordings: `live` adds what
 * only live needs, which is staying close behind the newest frame and forgetting the past.
 *
 * It is written against small interfaces, not against the browser's classes, so its rules are
 * tested without a media stack (mse.test.ts). The browser's own MediaSource, SourceBuffer and
 * <video> fit them.
 *
 * The live rules, in seconds of video:
 *
 * - The player aims at LIVE_EDGE_SECONDS behind the newest frame. A player right at the edge
 *   has no cushion and stalls on every frame. Its first picture is where its owner says
 *   (`startAt`: the edge of the server's first burst, less LIVE_EDGE_SECONDS), decoded out of
 *   sight from the keyframe before it; without one it begins at the keyframe the burst starts
 *   with. A start closer to the edge than LIVE_EDGE_SECONDS gets its cushion at the first stall,
 *   by the hold below.
 * - Whenever more than LIVE_LAG_LIMIT_SECONDS (the edge plus half a second) is buffered ahead,
 *   it jumps to the edge. Without this a player sits wherever the first burst left it, and
 *   falls behind for good by the length of every pause of the camera.
 * - After a stall (`waiting`): with video ahead it jumps to the edge; with none it holds the
 *   picture until LIVE_EDGE_SECONDS are buffered again and then plays. It never seeks back.
 *   A `waiting` before anything is buffered is the start, and is left alone.
 * - Both distances grow with the camera's frame length: the edge is at least one and a half
 *   frames, and the limit at least one frame more than the edge. At 5 frames a second and
 *   above nothing changes.
 * - A slow camera is not played, it is stepped. A browser stalls when the playhead reaches
 *   the last buffered frame, so a video cannot play towards a frame that comes a second
 *   later without stalling at every one, or sitting seconds behind. With frames of
 *   STEP_ENTER_SECONDS or longer the video is paused and, after every append, moved to the
 *   middle of the newest frame: every frame is shown, one frame late (measured in Chrome
 *   154: 1006 ms behind at 1 frame a second, 508 ms at 2, no stall, none dropped). It plays
 *   again when the frames get shorter than STEP_LEAVE_SECONDS.
 * - It keeps LIVE_KEEP_SECONDS behind the playhead and removes what is older, in steps of
 *   LIVE_TRIM_SLACK_SECONDS and only up to a keyframe it has seen (see fragment.ts for why).
 *
 * A live player can be steered: its owner moves the playhead and starts it (handOver.ts, when
 * one stream's picture takes over from another's). A steered player never plays, seeks, holds
 * or steps by itself; it only takes the frames in and trims, keeping LIVE_KEEP_SECONDS behind
 * its newest frame (or its playhead, if that is later). `steer(false)` lets it go: from then
 * on it plays and follows the rules above. Let go `gently` (after a hand-over, whose picture
 * must not skip), a player further behind than the limit catches up by playing at GENTLE_RATE
 * instead of jumping; more than GENTLE_MAX_SECONDS behind, it catches up patiently (below).
 *
 * Patiently (`steer` with `patiently`, a gentle let-go too far behind, or a player kept patient
 * with `keepPatient` while another stream of the camera is decoded beside it): it plays at
 * PATIENT_RATE however far behind, is said to be catching up (`onCatchingUp`, `catchingUp`)
 * until it is at its edge (`onCaughtUp`), and never jumps meanwhile, but after PATIENT_MAX_MS
 * still more than PATIENT_MAX_SECONDS behind. A player kept patient catches up so after a stall
 * with video ahead and past the lag limit too, instead of jumping.
 */
import type { MediaSourceLike } from './codecs';
import { startsWithKeyframe } from './fragment';

/**
 * How far behind the newest frame a live player sits. 0.3 s played a loopback stream in
 * Chrome 154 for 20 s with no dropped frame and no stall (the Task 14 review's measurement);
 * 0.2 s more is added here for a real network and for sub streams of few frames per second.
 */
export const LIVE_EDGE_SECONDS = 0.5;
/** A live player with more than this buffered ahead jumps to the edge. */
export const LIVE_LAG_LIMIT_SECONDS = LIVE_EDGE_SECONDS + 0.5;
/** How much a live player keeps behind the playhead. */
export const LIVE_KEEP_SECONDS = 10;
/** A live player trims only when this much more than it keeps has gathered, not on every frame. */
export const LIVE_TRIM_SLACK_SECONDS = 5;
/**
 * A live buffer longer than this could not be trimmed (no keyframe was seen where one was
 * needed). The player fails, and its owner starts over with a new media source.
 */
export const LIVE_MAX_BUFFER_SECONDS = 120;
/** A live queue larger than this means the tab cannot keep up; the player fails and its owner reconnects. */
export const MAX_LIVE_QUEUE_BYTES = 32 * 1024 * 1024;
/** A live stream whose last two frames are both this long or longer is stepped, not played. */
export const STEP_ENTER_SECONDS = 0.4;
/** A stepped stream plays again when a frame is shorter than this. Lower than the way in, so a pace at the border does not flap. */
export const STEP_LEAVE_SECONDS = 0.3;
/** How fast a player let go gently after a hand-over plays until it is at its edge again. */
export const GENTLE_RATE = 1.25;
/**
 * Further behind than this, a player let go gently catches up patiently instead (PATIENT_RATE,
 * said as catching up). It used to jump; a jump of seconds while live is what a project decision rules
 * out (Task 49, measured after hand-overs under load).
 */
export const GENTLE_MAX_SECONDS = 3;
/**
 * A picture let go patiently (a hand-over that held it as long as a picture may stand still)
 * catches up at this rate, however far behind, and is said to be catching up meanwhile (owner
 * ruling 2026-10-16: by speed, never by a jump).
 */
export const PATIENT_RATE = 1.5;
/**
 * Only if it is still more than this far behind after this long catching up does it jump, and
 * then while it is still said to be catching up.
 */
export const PATIENT_MAX_SECONDS = 10;
export const PATIENT_MAX_MS = 10_000;
/** How much a player of recordings keeps behind the playhead when the buffer is full. */
const KEEP_BEHIND_SECONDS = 5;
/** A removal ends this far before a keyframe, so that rounding can never take the keyframe with it. */
const KEYFRAME_GUARD_SECONDS = 0.001;
/** A stepped player already this close to where it should be is left there. */
const STEP_MIN_SECONDS = 0.01;
/** A jump forward of less than this is not worth a seek. */
const JUMP_MIN_SECONDS = 0.05;

export interface TimeRangesLike {
  readonly length: number;
  start(index: number): number;
  end(index: number): number;
}

/** What of SourceBuffer the player uses. */
export interface SourceBufferLike {
  readonly updating: boolean;
  readonly buffered: TimeRangesLike;
  timestampOffset: number;
  appendBuffer(bytes: ArrayBuffer): void;
  remove(start: number, end: number): void;
  changeType(mime: string): void;
  abort(): void;
  addEventListener(type: 'updateend' | 'error', listener: () => void): void;
  removeEventListener(type: 'updateend' | 'error', listener: () => void): void;
}

/** What of a MediaSource object the player uses. */
export interface MediaSourceInstance {
  readonly readyState: string;
  /** Where the browser has them (Chrome, Safari's ManagedMediaSource): what a live source can seek to. */
  setLiveSeekableRange?(start: number, end: number): void;
  clearLiveSeekableRange?(): void;
  addSourceBuffer(mime: string): SourceBufferLike;
  addEventListener(type: 'sourceopen', listener: () => void): void;
  removeEventListener(type: 'sourceopen', listener: () => void): void;
}

/** The class itself: `MediaSource`, `ManagedMediaSource`, or a test's stand-in. */
export type MediaSourceClass = MediaSourceLike & (new () => MediaSourceInstance);

/** What of a <video> element the player uses. */
export interface VideoLike {
  currentTime: number;
  playbackRate: number;
  readonly seeking: boolean;
  /** HAVE_METADATA (1) once the init segment is taken in; HAVE_CURRENT_DATA (2) with a picture. */
  readonly readyState: number;
  src: string;
  removeAttribute(name: string): void;
  load(): void;
  play(): Promise<void>;
  pause(): void;
  addEventListener(type: string, listener: () => void): void;
  removeEventListener(type: string, listener: () => void): void;
}

type Step =
  | { kind: 'append'; bytes: ArrayBuffer; retried: boolean }
  | { kind: 'offset'; seconds: number }
  | { kind: 'type'; mime: string }
  | { kind: 'remove'; start: number; end: number; done?: () => void };

export interface MsePlayerOptions {
  live?: boolean;
  /** For a live player: its owner moves the playhead and starts it, until `steer(false)`. */
  steered?: boolean;
  /**
   * For a live player that is not steered: where on its timeline its first picture is, in
   * seconds, instead of the keyframe the stream starts with. The playhead is moved there once
   * the init segment is in and before any frame is, so the browser decodes from the keyframe
   * up to there without showing any of it, and the first picture shown is that moment's. From
   * there it catches up gently, should the decoding have left it behind its edge.
   */
  startAt?: number;
  /**
   * For a live player started at `startAt`, or one that began catching up (`onCatchingUp`):
   * called when its picture is at its edge again (decoded there and, if the decoding left it
   * behind, caught up by speed or by a jump).
   */
  onCaughtUp?: () => void;
  /**
   * For a live player kept patient (`keepPatient`): called when a stall or a lag past the limit
   * made it catch up by speed instead of jumping. `onCaughtUp` follows once it is at its edge.
   */
  onCatchingUp?: () => void;
  /**
   * For a live player started at `startAt`: asks for its turn to decode its first picture, which
   * may be seconds of video (see `ColdStarts` in livePlayer.ts). `go` is called when it may; the
   * function returned gives the turn back, or gives up the wait. Without it the player goes at once.
   */
  takeTurn?: (go: () => void) => () => void;
  /** Called once, when the player gives up. Its owner shows why and starts over. */
  onFailed?: (reason: string) => void;
  /**
   * For recordings: the latest keyframe at or before a time, or null. When the buffer is full a
   * player of recordings makes room only up to such a keyframe (a removal that ends between two
   * keyframes is extended to the next one, which may be the picture being shown).
   */
  keyframeAtOrBefore?: (seconds: number) => number | null;
}

export class MsePlayer {
  private readonly source: MediaSourceInstance;
  private buffer: SourceBufferLike | null = null;
  private readonly steps: Step[] = [];
  /** The step the buffer is working on, or 'room' for a removal that makes room for the next append. */
  private inFlight: Step | 'room' | null = null;
  private url: string | null = null;
  private stopped = false;
  private reason: string | null = null;
  /** Where the keyframes the live player has appended start, oldest first. */
  private readonly keyframes: number[] = [];
  /** True while a live player waits, paused, for its cushion. */
  private holding = false;
  /** True while a live player shows a slow stream frame by frame, paused. */
  private stepping = false;
  /** Where the buffer ended when the append in flight began. */
  private appendedAt: number | null = null;
  /** By how much the last two appends made the buffer longer: the length of their frames. */
  private growths: number[] = [];
  private resolveStart: (() => void) | null = null;
  private mime = '';
  /** Waiting for the queue to run empty (`whenIdle`). */
  private idleWaiters: (() => void)[] = [];
  /** True while the owner moves the playhead (see the top of the file). */
  private steered: boolean;
  /** True from a gentle let-go until the player is at its edge again. */
  private gentle = false;
  /** When a patient catch-up began (`steer` with `patiently`); null for none. */
  private patientSince: number | null = null;
  /** True from a start at `startAt` until the player plays at its edge (`onCaughtUp`). */
  private catching = false;
  /** Where the first picture is to be (`startAt`), until the playhead is moved there. */
  private startAt: number | null;
  /** True from the init segment's end until the playhead is moved to `startAt`: no frame goes in meanwhile. */
  private awaitingStart = false;
  /** True while a stall or a lag catches up by speed instead of a jump (`keepPatient`). */
  private patience = false;
  /** Gives back the turn to decode a first picture (`takeTurn`), or gives up waiting for one. */
  private releaseTurn: (() => void) | null = null;

  constructor(
    private readonly video: VideoLike,
    Source: new () => MediaSourceInstance,
    private readonly options: MsePlayerOptions = {},
  ) {
    // A new media source for every player: a connection's MP4 timeline starts over at zero.
    this.source = new Source();
    this.steered = options.live === true && options.steered === true;
    const startAt = options.startAt;
    this.startAt =
      options.live === true && !this.steered && startAt !== undefined && startAt > 0
        ? startAt
        : null;
  }

  /**
   * A live player just let go gently that is behind its edge is said to be catching up, as one
   * started at `startAt` is, until `onCaughtUp`. True when it is behind.
   */
  markCatchingUp(): boolean {
    if (this.gentle) this.catching = true;
    return this.catching;
  }

  /** For a live player started at `startAt`, or marked: true until its picture is at its edge. */
  get catchingUp(): boolean {
    return this.catching;
  }

  /**
   * While on, a live player never jumps to its edge after a stall, nor when it has fallen behind
   * by more than the limit: it catches up by speed (PATIENT_RATE) and says so (`onCatchingUp`),
   * with the same way out as a patient let-go (PATIENT_MAX_MS, PATIENT_MAX_SECONDS). For a
   * picture on screen while another stream is decoded behind it (a slow switch): the two share
   * the decoder, the picture on screen stalls now and then, and it is said to be live (owner
   * ruling 2026-10-16: by speed, never by a jump while live).
   */
  keepPatient(on: boolean): void {
    this.patience = on;
  }

  /** Whether the owner moves the playhead. */
  get isSteered(): boolean {
    return this.steered;
  }

  /**
   * Hands the playhead to the owner (true), or back to the player (false), which then plays
   * and follows the live edge from where the owner left it.
   */
  steer(steered: boolean, gently = false, patiently = false): void {
    if (!this.options.live || this.steered === steered) return;
    this.steered = steered;
    if (steered || this.stopped || this.reason !== null) return;
    this.holding = false;
    this.gentle = gently || patiently;
    // Patiently: by speed however far behind, said as catching up (see PATIENT_RATE).
    this.patientSince = patiently ? Date.now() : null;
    if (patiently) this.catching = true;
    this.play();
    if (this.steps.length === 0 && this.inFlight === null) this.followEdge();
  }

  /** For a live player: the length of the stream's frames as the buffer shows them, in seconds; 0 until known. */
  get frameLength(): number {
    return this.frameSeconds();
  }

  /** For a live player: where the newest keyframe at or before `seconds` starts, or null. */
  keyframeBefore(seconds: number): number | null {
    const index = this.keyframes.findLastIndex((time) => time <= seconds + 1e-6);
    return index < 0 ? null : (this.keyframes[index] ?? null);
  }

  /** For a live player: where the oldest keyframe at or after `seconds` starts, or null. */
  keyframeAfter(seconds: number): number | null {
    return this.keyframes.find((time) => time >= seconds - 1e-6) ?? null;
  }

  /** Why the player gave up, or null while it works. */
  get failed(): string | null {
    return this.reason;
  }

  /** The bytes handed to `append` that are not in the buffer yet. */
  get queuedBytes(): number {
    const waiting = this.inFlight !== null && this.inFlight !== 'room' ? [this.inFlight] : [];
    return [...waiting, ...this.steps].reduce(
      (sum, step) => sum + (step.kind === 'append' ? step.bytes.byteLength : 0),
      0,
    );
  }

  /**
   * Attaches the source to the video element and makes the source buffer. Resolves when the
   * source is open; appends made before that wait in the queue. A live player starts playing
   * by itself (the element must be muted for a browser to allow that).
   */
  start(mime: string): Promise<void> {
    return new Promise((resolve) => {
      this.resolveStart = resolve;
      this.mime = mime;
      this.source.addEventListener('sourceopen', this.onSourceOpen);
      this.video.addEventListener('error', this.onVideoError);
      if (this.options.live) this.video.addEventListener('waiting', this.onWaiting);
      // An object address takes a MediaSource; the interface here is the part of it the player uses.
      this.url = URL.createObjectURL(this.source as unknown as MediaSource);
      this.video.src = this.url;
      if (this.options.live && !this.steered) this.play();
    });
  }

  append(bytes: ArrayBuffer): void {
    if (this.stopped || this.reason !== null) return;
    this.steps.push({ kind: 'append', bytes, retried: false });
    if (this.options.live && this.queuedBytes > MAX_LIVE_QUEUE_BYTES) {
      this.fail('The video fell too far behind.');
      return;
    }
    this.pump();
  }

  /** Where on the player's timeline the next appended file begins, in seconds. Not for live. */
  setTimestampOffset(seconds: number): void {
    if (this.stopped || this.reason !== null) return;
    this.steps.push({ kind: 'offset', seconds });
    this.pump();
  }

  changeType(mime: string): void {
    if (this.stopped || this.reason !== null) return;
    this.steps.push({ kind: 'type', mime });
    this.pump();
  }

  /**
   * Forgets everything buffered and queued, for a seek to somewhere else. An append already in
   * the buffer's hands finishes first. Does not resolve on a player that stopped or failed.
   */
  clear(): Promise<void> {
    this.steps.length = 0;
    return new Promise((resolve) => {
      if (this.stopped || this.reason !== null) return;
      this.steps.push({ kind: 'remove', start: 0, end: Infinity, done: resolve });
      this.pump();
    });
  }

  /**
   * Removes a stretch of the buffer, after what is queued before it. The owner chooses where:
   * a source buffer extends a removal to the next keyframe, so it should end just before one.
   * Resolves at once on a player that stopped or failed.
   */
  remove(start: number, end: number): Promise<void> {
    return new Promise((resolve) => {
      if (this.stopped || this.reason !== null) {
        resolve();
        return;
      }
      this.steps.push({ kind: 'remove', start, end, done: resolve });
      this.pump();
    });
  }

  /** What the source buffer holds, in seconds of the player's timeline; null before it exists. */
  get buffered(): TimeRangesLike | null {
    return this.buffer?.buffered ?? null;
  }

  /**
   * Resolves when everything handed to the player so far is in the buffer, or at once when the
   * player stopped or failed.
   */
  whenIdle(): Promise<void> {
    return new Promise((resolve) => {
      this.idleWaiters.push(resolve);
      this.settleIdle();
    });
  }

  private settleIdle(): void {
    const idle =
      this.stopped ||
      this.reason !== null ||
      (this.buffer !== null &&
        this.steps.length === 0 &&
        this.inFlight === null &&
        !this.buffer.updating);
    if (!idle || this.idleWaiters.length === 0) return;
    const waiters = this.idleWaiters;
    this.idleWaiters = [];
    for (const resolve of waiters) resolve();
  }

  /** Releases the video element, the media source and its object address. Safe to call twice. */
  stop(): void {
    if (this.stopped) return;
    this.stopped = true;
    this.steps.length = 0;
    this.inFlight = null;
    this.source.removeEventListener('sourceopen', this.onSourceOpen);
    this.video.removeEventListener('error', this.onVideoError);
    this.video.removeEventListener('waiting', this.onWaiting);
    this.video.removeEventListener('loadedmetadata', this.onMetadata);
    this.video.removeEventListener('seeked', this.onFirstSeeked);
    this.giveTurnBack();
    const buffer = this.buffer;
    this.buffer = null;
    if (buffer) {
      buffer.removeEventListener('updateend', this.onUpdateEnd);
      buffer.removeEventListener('error', this.onBufferError);
      try {
        // An append in flight would otherwise keep its bytes until the source is collected.
        if (buffer.updating && this.source.readyState === 'open') buffer.abort();
      } catch {
        // The source closed under it: there is nothing left to abort.
      }
    }
    if (this.url !== null) {
      this.video.removeAttribute('src');
      this.video.load();
      URL.revokeObjectURL(this.url);
      this.url = null;
    }
    this.settleIdle();
  }

  private readonly onSourceOpen = (): void => {
    this.source.removeEventListener('sourceopen', this.onSourceOpen);
    if (this.stopped || this.buffer) return;
    try {
      this.buffer = this.source.addSourceBuffer(this.mime);
    } catch (error) {
      this.fail(error instanceof Error ? error.message : 'The browser refused the video.');
      return;
    }
    this.buffer.addEventListener('updateend', this.onUpdateEnd);
    this.buffer.addEventListener('error', this.onBufferError);
    this.resolveStart?.();
    this.resolveStart = null;
    this.pump();
  };

  private readonly onUpdateEnd = (): void => {
    if (this.reason !== null) return;
    const done = this.inFlight;
    this.inFlight = null;
    if (this.options.live && done !== null && done !== 'room' && done.kind === 'append') {
      const grown = (this.edge() ?? 0) - (this.appendedAt ?? 0);
      // The init segment adds nothing, and is no frame.
      if (grown > 0) this.growths = [...this.growths.slice(-1), grown];
      if (this.startAt !== null && !this.steered && !this.awaitingStart) {
        // The init segment is in and no frame is. Once the element has taken in the metadata
        // (a moment later in Chrome; before that a move of the playhead is only remembered,
        // and the keyframe at zero is shown first), the playhead goes to the first picture:
        // the browser waits for that moment and decodes the frames before it without showing
        // them. No frame is appended until then.
        this.awaitingStart = true;
        this.video.addEventListener('loadedmetadata', this.onMetadata);
        this.onMetadata();
      }
    }
    if (done !== null && done !== 'room' && done.kind === 'remove') done.done?.();
    if (this.options.live && this.steps.length === 0) this.followEdge();
    this.pump();
  };

  private readonly onMetadata = (): void => {
    if (!this.awaitingStart || this.stopped || this.reason !== null) return;
    if (this.video.readyState < 1) return;
    this.video.removeEventListener('loadedmetadata', this.onMetadata);
    const takeTurn = this.options.takeTurn;
    if (takeTurn && this.startAt !== null && !this.steered && this.source.setLiveSeekableRange) {
      // Its turn to decode first: frames wait in the queue (they are not appended, so nothing is
      // decoded), and the socket goes on being read.
      if (this.releaseTurn !== null) return;
      let waiting = true;
      const release = takeTurn(() => {
        if (!waiting) return;
        waiting = false;
        this.goToStart();
      });
      this.releaseTurn = () => {
        waiting = false;
        release();
      };
      return;
    }
    this.goToStart();
  };

  private giveTurnBack(): void {
    const release = this.releaseTurn;
    this.releaseTurn = null;
    release?.();
  }

  /** The playhead goes to the first picture (`startAt`), and the frames go in. */
  private goToStart(): void {
    if (!this.awaitingStart || this.stopped || this.reason !== null) return;
    this.awaitingStart = false;
    if (this.startAt !== null && !this.steered && this.source.setLiveSeekableRange) {
      // A live source with nothing buffered has nothing seekable, and a move of the playhead
      // would be dropped: the moment is made seekable until the element has gone there.
      try {
        this.source.setLiveSeekableRange(0, this.startAt);
        this.video.addEventListener('seeked', this.onFirstSeeked);
        this.video.currentTime = this.startAt;
        this.gentle = true;
        this.catching = true;
      } catch {
        // The source closed under it: the player stops anyway.
      }
    } else if (this.startAt !== null && !this.steered) {
      // No live seekable range here: it starts at the keyframe, as before, with nothing to
      // catch up by speed. Its owner is told at once, or it would wait for ever.
      this.options.onCaughtUp?.();
    }
    this.startAt = null;
    if (!this.video.seeking) this.giveTurnBack();
    this.pump();
  }

  /** The first picture is there: what is seekable is what is buffered again. */
  private readonly onFirstSeeked = (): void => {
    this.video.removeEventListener('seeked', this.onFirstSeeked);
    // Decoded: the next player waiting for its turn may decode its own.
    this.giveTurnBack();
    try {
      if (this.source.readyState === 'open') this.source.clearLiveSeekableRange?.();
    } catch {
      // Closed meanwhile: nothing to clear.
    }
  };

  private readonly onBufferError = (): void => {
    this.fail('The browser could not decode the video.');
  };

  private readonly onVideoError = (): void => {
    this.fail('The browser could not play the video.');
  };

  /** A live player stalled: it ran out of video, or stands in front of a hole. */
  private readonly onWaiting = (): void => {
    // A seek stalls too, until its picture is decoded; that is not a stall of the stream.
    if (this.stopped || this.reason !== null || this.video.seeking || this.steered) return;
    const edge = this.edge();
    // Nothing is buffered yet: this is the start. A hold here would only delay the first picture.
    // A stepped stream is paused and does not stall; an event from before it was is not for it.
    if (edge === null || this.stepping) return;
    const behind = this.edgeSeconds();
    if (edge - behind > this.video.currentTime + JUMP_MIN_SECONDS) {
      if (this.patience && !this.gentle) {
        // Kept patient: by speed, said as catching up, never a jump.
        this.beginPatient();
        return;
      }
      if (this.patience) return;
      this.video.currentTime = edge - behind;
      return;
    }
    // Too little is buffered to play smoothly. Seeking back would show the same moment twice
    // (and for ever, once the camera is gone), so the picture is held until the cushion is back.
    this.holding = true;
    this.video.pause();
  };

  /** Catches up by speed from here, patiently, and says so (see `keepPatient`). */
  private beginPatient(): void {
    this.gentle = true;
    this.patientSince = Date.now();
    this.holding = false;
    if (this.video.playbackRate !== PATIENT_RATE) this.video.playbackRate = PATIENT_RATE;
    if (!this.catching) {
      this.catching = true;
      this.options.onCatchingUp?.();
    }
    this.play();
  }

  private play(): void {
    this.video.play().catch(() => {
      // Interrupted by a hold or by the player stopping, or refused by the browser. A refused
      // start leaves the first picture standing; the next play() after a hold tries again.
    });
  }

  /**
   * The camera's frame length as the buffer shows it: the shorter of the last two frames, so
   * that the one long frame after a pause of the camera is not taken for its pace. Zero until
   * two frames are in.
   */
  private frameSeconds(): number {
    return this.growths.length < 2 ? 0 : Math.min(...this.growths);
  }

  /** How far behind the newest frame to play: LIVE_EDGE_SECONDS, or one and a half frames if that is more. */
  private edgeSeconds(): number {
    return Math.max(LIVE_EDGE_SECONDS, 1.5 * this.frameSeconds());
  }

  /** With more than this buffered ahead, jump: the edge plus half a second, or plus a frame if that is more. */
  private lagLimitSeconds(): number {
    return (
      this.edgeSeconds() + Math.max(LIVE_LAG_LIMIT_SECONDS - LIVE_EDGE_SECONDS, this.frameSeconds())
    );
  }

  private edge(): number | null {
    const ranges = this.buffer?.buffered;
    return ranges && ranges.length > 0 ? ranges.end(ranges.length - 1) : null;
  }

  private fail(reason: string): void {
    if (this.stopped || this.reason !== null) return;
    this.reason = reason;
    this.steps.length = 0;
    this.inFlight = null;
    this.giveTurnBack();
    this.options.onFailed?.(reason);
    this.settleIdle();
  }

  private pump(): void {
    const buffer = this.buffer;
    while (
      buffer &&
      !buffer.updating &&
      this.inFlight === null &&
      !this.awaitingStart &&
      !this.stopped &&
      this.reason === null
    ) {
      const step = this.steps.shift();
      if (!step) {
        this.settleIdle();
        return;
      }
      try {
        if (step.kind === 'offset') {
          buffer.timestampOffset = step.seconds;
        } else if (step.kind === 'type') {
          buffer.changeType(step.mime);
        } else if (step.kind === 'remove') {
          buffer.remove(step.start, step.end);
          this.inFlight = step;
        } else {
          const at = this.edge() ?? 0;
          buffer.appendBuffer(step.bytes);
          this.inFlight = step;
          this.appendedAt = at;
          // A frame starts where the buffer ended: the stream has no holes (a hole ends the connection).
          if (this.options.live && startsWithKeyframe(step.bytes) === true) this.keyframes.push(at);
        }
      } catch (error) {
        if (
          step.kind === 'append' &&
          !step.retried &&
          !this.options.live &&
          this.isFull(error) &&
          this.makeRoom(buffer)
        ) {
          step.retried = true;
          this.steps.unshift(step);
          return;
        }
        // A live player does not make room: its buffer is short already, so something is wrong.
        this.fail(error instanceof Error ? error.message : 'The browser refused the video.');
      }
    }
  }

  private isFull(error: unknown): boolean {
    return error instanceof DOMException && error.name === 'QuotaExceededError';
  }

  /** Removes what lies well behind the playhead. False when there is nothing to remove. */
  private makeRoom(buffer: SourceBufferLike): boolean {
    const behind = this.video.currentTime - KEEP_BEHIND_SECONDS;
    const keyframe = this.options.keyframeAtOrBefore;
    let end = behind;
    if (keyframe) {
      const at = keyframe(behind);
      if (at === null) return false;
      end = at - KEYFRAME_GUARD_SECONDS;
    }
    if (buffer.buffered.length === 0 || end <= buffer.buffered.start(0)) return false;
    buffer.remove(buffer.buffered.start(0), end);
    this.inFlight = 'room';
    return true;
  }

  /** Keeps a live player close behind the newest frame, and its buffer short. Runs when the queue is empty. */
  private followEdge(): void {
    const ranges = this.buffer?.buffered;
    if (!ranges || ranges.length === 0) return;
    const start = ranges.start(0);
    const edge = ranges.end(ranges.length - 1);
    const video = this.video;
    if (this.steered) {
      this.trim(start, edge, Math.max(video.currentTime, edge - LIVE_EDGE_SECONDS));
      return;
    }

    // The server starts every viewer at zero. Should it ever not, play from where the video starts.
    if (video.currentTime < start) video.currentTime = start;
    if (this.gentle && video.seeking) {
      // On the way to the first picture (`startAt`): nothing to judge until it is there.
      this.trim(start, edge, video.currentTime);
      return;
    }
    const frame = this.frameSeconds();
    if (frame >= (this.stepping ? STEP_LEAVE_SECONDS : STEP_ENTER_SECONDS)) {
      if (!this.stepping) {
        this.stepping = true;
        this.holding = false;
        video.pause();
      }
      // A stepped stream shows its newest frame: nothing to catch up by speed.
      if (this.gentle) {
        this.gentle = false;
        this.patientSince = null;
        video.playbackRate = 1;
      }
      // The middle of the newest frame: well inside it, whatever rounding does to its ends.
      const target = edge - frame / 2;
      if (!video.seeking && Math.abs(video.currentTime - target) > STEP_MIN_SECONDS) {
        video.currentTime = target;
      }
    } else {
      if (this.stepping) {
        // Faster again: play, as soon as the cushion is there.
        this.stepping = false;
        this.holding = true;
      }
      const behind = this.edgeSeconds();
      const lag = edge - video.currentTime;
      const patient = this.patientSince !== null;
      const outOfPatience =
        patient &&
        Date.now() - (this.patientSince ?? 0) > PATIENT_MAX_MS &&
        lag > PATIENT_MAX_SECONDS;
      if (this.gentle && (patient ? !outOfPatience : lag < GENTLE_MAX_SECONDS)) {
        // Faster until it is where it should be, then its own pace: no skip after a hand-over.
        const fast = patient ? PATIENT_RATE : GENTLE_RATE;
        const rate = lag > behind + JUMP_MIN_SECONDS ? fast : 1;
        if (video.playbackRate !== rate) video.playbackRate = rate;
        if (rate === 1) {
          this.gentle = false;
          this.patientSince = null;
        }
      } else if (
        !video.seeking &&
        lag > this.lagLimitSeconds() &&
        ((this.gentle && !patient) || (this.patience && !outOfPatience))
      ) {
        // Let go gently (a hand-over, a first picture) but further behind than that catches up
        // by, or kept patient and too far behind: by speed, said as catching up, never a jump
        // while said to be live (owner ruling 2026-10-16).
        this.beginPatient();
      } else {
        if (this.gentle) {
          this.gentle = false;
          this.patientSince = null;
          video.playbackRate = 1;
        }
        if (!video.seeking && lag > this.lagLimitSeconds()) video.currentTime = edge - behind;
      }
      if (this.holding && edge - video.currentTime >= behind) {
        this.holding = false;
        this.play();
      }
    }

    this.trim(start, edge, video.currentTime);
    if (this.catching && !this.gentle) {
      this.catching = false;
      this.options.onCaughtUp?.();
    }
  }

  /** Removes what lies more than LIVE_KEEP_SECONDS behind `from`, up to a keyframe; fails a buffer that cannot be trimmed. */
  private trim(start: number, edge: number, from: number): void {
    const keepFrom = from - LIVE_KEEP_SECONDS;
    if (keepFrom - start >= LIVE_TRIM_SLACK_SECONDS) {
      const index = this.keyframes.findLastIndex((time) => time <= keepFrom);
      const end = (this.keyframes[index] ?? start) - KEYFRAME_GUARD_SECONDS;
      if (end > start) {
        this.keyframes.splice(0, index);
        this.steps.push({ kind: 'remove', start, end });
        return;
      }
    }
    if (edge - start > LIVE_MAX_BUFFER_SECONDS) {
      this.fail('The video buffer grew too long.');
    }
  }
}
