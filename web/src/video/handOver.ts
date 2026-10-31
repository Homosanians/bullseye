/*
 * The hand-over from the picture on screen to the picture of another connection: another
 * stream of the same camera (sub to main and back), or a new connection to the same stream.
 * Two stacked video elements; the one in front plays, the next one is filled out of sight.
 *
 * Each connection's MP4 timeline starts at zero at its own first frame, a keyframe that may be
 * a whole group of pictures old. The description says where that zero is on the server's clock
 * (`startMs`), so both pictures are compared in milliseconds of that clock ("unified" here).
 *
 * The rules, measured in Chrome 155 (Task 41):
 *
 * - The next video is steered: it does not play by itself. When its buffer reaches past the
 *   moment on screen, it is moved a little ahead of the front's frame (the lead), paused, so
 *   that Chrome decodes from the keyframe before it and shows nothing of that (the element is
 *   behind the front one). A seek costs about 15 ms plus 35 ms per second from the keyframe
 *   at 1080p (70 ms two seconds into a group of pictures, 440 ms thirteen seconds in). The lead
 *   is that cost (the longest seen so far, if longer), at least two of the front's frames and
 *   at most MAX_LEAD_MS. A long group of pictures takes a long seek: with a lead as long, the
 *   picture on screen plays on meanwhile, where a short one would be held still for it.
 * - The target is the start of one of the next stream's frames (from its keyframes and its
 *   frame length), so the decoded frame is known at `seeked`. Chrome often presents a paused,
 *   seeked frame without a frame callback.
 * - The decoded frame is where the next picture is parked. The two change places while the
 *   front shows a frame whose next frame is at or before the parked one, and the parked one at
 *   most two frames after that: on screen the next picture is then the front's next frame, or
 *   one or two after (a step of one to three frames), never an older one, whatever the two
 *   streams' frame grids are (a skew that is not a whole number of frames). Two frames of
 *   room, not one: a front whose frame callbacks skip a frame does not miss the moment.
 * - The next stream's cached group starts at its newest keyframe, which is often newer than
 *   the picture on screen (a live picture plays half a second behind its newest frame). While
 *   the front has more than CATCH_UP_FROM_MS to go to the parked frame, it plays at
 *   CATCH_UP_RATE: it gets there in half the time, with no jump either way. Never for more than
 *   CATCH_UP_MAX_MS in all per hand-over: longer reads as fast-forward (seen at GOP 15 s, up to
 *   2.9 s). After that it plays at CATCH_UP_SLOW_RATE, if that gets it there within
 *   CATCH_UP_SLOW_MAX_MS, and at its own pace otherwise: the switch then simply waits.
 * - If the front got past that window while the next was decoded, the next one is moved again,
 *   with the same rule from where the front is now.
 * - If the front would leave the window while the next is still decoding, the front is held on
 *   its frame (paused, never moved back). Once parked it changes places at once if the parked
 *   frame is within the window; if it is further on, the front plays again and the two change
 *   places when it gets there. A held front never changes places with a frame further on: that
 *   would be a skip forward.
 * - From the commit on, the front is steered too: its own player would chase its live edge with
 *   a jump forward (a skip on screen) once a hold has let video gather ahead of it. It is held,
 *   played and sped up by the hand-over alone, and given back to its player on a cancel.
 * - Only a front whose connection is over (a reconnect) and whose buffer ends before the
 *   parked frame, or that has shown nothing new for FROZEN_MS, changes places at once.
 *
 * - A front is held for HOLD_LIMIT_MS in all, at most: a picture standing still is not live
 *   (owner ruling 2026-10-16). A long group of pictures decoded beside others can
 *   take seconds. After that the hand-over is overdue (`onOverdue`): the front plays on and is
 *   never held again, the next one is sent ahead by what its seeks have cost so far, without the
 *   cap of MAX_LEAD_MS, and the two change places by the same window as any hand-over, once the
 *   front (caught up meanwhile) gets there: seamless, only later.
 *
 * Every frame callback of the browser (`requestVideoFrameCallback`) moves this along; a timer
 * does too, for a browser without them and for a front that presents nothing.
 */
import type { MsePlayer, TimeRangesLike, VideoLike } from './mse';

/** A video element as the hand-over uses it: Chrome's, or a test's stand-in. */
export interface FramedVideo extends VideoLike {
  readonly paused: boolean;
  readonly readyState: number;
  playbackRate: number;
  requestVideoFrameCallback?(
    callback: (now: number, metadata: { mediaTime: number }) => void,
  ): number;
  cancelVideoFrameCallback?(handle: number): void;
}

/**
 * Where a stretch of a stream's media timeline sits on the server's clock (Task 73): from `from` seconds on, time zero
 * is `startMs`. The server moves time zero when the camera's timeline re-anchors (`shift`), and what is buffered from
 * before keeps the zero it was made with.
 */
export interface TimeSegment {
  from: number;
  startMs: number;
}

/** One of the two pictures: its element, its player and where its time zero is. */
export interface HandOverSide {
  video: FramedVideo;
  player: MsePlayer;
  /** The server-clock moment of the connection's time zero, in Unix milliseconds. */
  startMs: number;
  /**
   * The stretches of its timeline with their own time zero, oldest first, the first from 0 (read at each use: the owner
   * may add one). Without it, `startMs` holds for all of it. `offsetMs` is added to every `startMs`.
   */
  segments?: readonly TimeSegment[];
  offsetMs?: number;
  /**
   * What the element can be sent to, where that is less than its player's buffer: with sound, only where the video and
   * the sound are both buffered. Chrome clamps a seek of a live source to that, and drops one, saying neither `seeking`
   * nor `seeked`, while it is empty (Task 13). Read at each use; the player's buffer without it.
   */
  playable?: () => TimeRangesLike | null;
}

/** Media seconds of a side to the unified clock. */
function unifiedAt(side: HandOverSide, seconds: number): number {
  const offset = side.offsetMs ?? 0;
  const segments = side.segments;
  if (!segments || segments.length === 0) return side.startMs + offset + seconds * 1000;
  let start = segments[0]?.startMs ?? side.startMs;
  for (const segment of segments) if (segment.from <= seconds) start = segment.startMs;
  return start + offset + seconds * 1000;
}

/** The unified clock to media seconds of a side: through the latest stretch that has begun by then. */
function mediaAt(side: HandOverSide, unified: number): number {
  const offset = side.offsetMs ?? 0;
  const segments = side.segments;
  if (!segments || segments.length === 0) return (unified - side.startMs - offset) / 1000;
  let chosen = segments[0];
  for (const segment of segments) {
    if (segment.startMs + offset + segment.from * 1000 <= unified) chosen = segment;
  }
  return (unified - (chosen?.startMs ?? side.startMs) - offset) / 1000;
}

/** How often the hand-over looks again when no frame callback comes. */
export const HAND_OVER_TICK_MS = 40;
/** The frame length assumed until the front has shown two frames. */
const DEFAULT_FRAME_MS = 40;
/** Rounding between two clocks counted in milliseconds and in seconds. */
const EPSILON_MS = 1;
/** What a seek costs, at least, and per second of video it has to decode from the keyframe. */
const SEEK_BASE_MS = 15;
const SEEK_MS_PER_SECOND = 35;
/** The lead is what the seek is expected to cost, never less than two frames and never more than this. */
const MIN_LEAD_FRAMES = 2;
export const MAX_LEAD_MS = 2000;
/**
 * A seek expected to cost this much or more is expensive (decoding a long group of pictures beside
 * the front): a keyframe of the next stream ahead of the front is then worth waiting for, however
 * far ahead. A cheaper seek is kept unless that keyframe is within MAX_LEAD_MS of the front.
 */
export const EXPENSIVE_SEEK_MS = 300;
/** The most a hand-over holds the front, in all; then it is overdue (see the top of the file). */
export const HOLD_LIMIT_MS = 2000;
/**
 * A seek of the next picture that took this long (decoding from a keyframe far behind, beside the
 * picture on screen) is not tried again: the next keyframe is waited for instead. Unloaded, a
 * seek thirteen seconds into a group at 1080p costs about 440 ms (Task 41).
 */
export const SLOW_SEEK_MS = 1000;
/** A front further than this from the parked frame plays faster to get there. */
export const CATCH_UP_FROM_MS = 120;
/** How fast it plays meanwhile. */
export const CATCH_UP_RATE = 2;
/** The most time a hand-over plays the front at CATCH_UP_RATE, in all. */
export const CATCH_UP_MAX_MS = 500;
/** After that, the rate it may play at, if it gets there within CATCH_UP_SLOW_MAX_MS. */
export const CATCH_UP_SLOW_RATE = 1.25;
export const CATCH_UP_SLOW_MAX_MS = 1000;
/** It does so only while it plays more than this behind its own newest frame. */
export const CATCH_UP_CUSHION_MS = 350;
/** A front that presented no new frame for this long, and three frames, shows nothing new. */
const FROZEN_MS = 1000;
/** Over this long, a next buffer that grew no faster than the clock is at its stream's newest frame. */
const PACE_WINDOW_MS = 80;
/** A seek that said `seeked` and presented nothing for this long is taken as parked where the playhead is. */
const SEEKED_GRACE_MS = 250;

export interface HandOverOptions {
  front: HandOverSide;
  next: HandOverSide;
  /** False: only fill the next picture; line it up and change places once `commit` is called. */
  committed: boolean;
  /**
   * Whether the front's connection still brings frames. A front that is not fed any more
   * (the connection before a reconnect) shows nothing past its buffer.
   */
  frontFed: boolean;
  /** The two change places now. Called once; the hand-over is over then. */
  onReady: () => void;
  /** The front has been held for HOLD_LIMIT_MS: it plays on, and the change of places will not be lined up. Once. */
  onOverdue?: () => void;
}

type Phase = 'idle' | 'seeking' | 'parked' | 'done';

export class HandOver {
  private phase: Phase = 'idle';
  private committed: boolean;
  private frontFed: boolean;
  /** Unified milliseconds: where the next one was sent, and where it was decoded. */
  private target = 0;
  private parkedAt = 0;
  private seekStartedAt = 0;
  private seekedAt: number | null = null;
  /** The longest seek seen so far, in milliseconds. */
  private seekMs = 0;
  private held = false;
  /** How long the front was held before the hold now, and since when it is held. */
  private heldMs = 0;
  private heldSince: number | null = null;
  private overdue = false;
  /** True once the front was taken from its player (see the top of the file). */
  private frontSteered = false;
  /** The front's newest presented frame, unified, and when it came. */
  private frontShown: number | null = null;
  private frontShownAt = 0;
  private frontSteps: number[] = [];
  /** True while `frontShown` is the playhead at the start, not a presented frame. */
  private seeded = false;
  private nextShown: number | null = null;
  /** The next buffer's end a while ago, to tell a burst from a stream at its newest frame. */
  private endSample: { at: number; end: number } | null = null;
  private lastPace: 'unknown' | 'burst' | 'live' = 'unknown';
  /** How long the front has played at CATCH_UP_RATE in this hand-over, and since when now. */
  private fastMs = 0;
  private fastSince: number | null = null;
  private timer: ReturnType<typeof setInterval> | null = null;
  private frontHandle: number | null = null;
  private nextHandle: number | null = null;

  constructor(private readonly options: HandOverOptions) {
    this.committed = options.committed;
    if (this.committed) this.steerFront();
    this.frontFed = options.frontFed;
    const { front, next } = options;
    this.watchFront();
    this.watchNext();
    next.video.addEventListener('seeked', this.onSeeked);
    next.video.addEventListener('loadeddata', this.evaluate);
    this.timer = setInterval(this.evaluate, HAND_OVER_TICK_MS);
    // Until the front presents its next frame, its playhead is the best there is.
    this.frontShown = this.unified(front, front.video.currentTime);
    this.frontShownAt = Date.now();
    this.seeded = true;
    this.evaluate();
  }

  /** Whether the front was held too long and the change of places is not lined up (see the top). */
  get isOverdue(): boolean {
    return this.overdue;
  }

  /** Whether the hand-over is over: the two changed places, or it was cancelled. */
  get done(): boolean {
    return this.phase === 'done';
  }

  /** Line the next picture up and change places as soon as it is there. */
  commit(): void {
    if (this.phase === 'done' || this.committed) return;
    this.committed = true;
    this.steerFront();
    this.evaluate();
  }

  /** The front's connection ended: its buffer will not grow any more. */
  frontStopped(): void {
    this.frontFed = false;
    this.evaluate();
  }

  /** Something new is buffered in the next player: look again. */
  poke(): void {
    this.evaluate();
  }

  /** Stops, without changing places. A front that was held plays on. */
  cancel(): void {
    if (this.phase === 'done') return;
    this.finish();
    // The front plays on under its own player again, wherever it was held.
    if (this.frontSteered) this.options.front.player.steer(false);
    this.frontSteered = false;
    this.unhold();
  }

  private finish(): void {
    this.catchUp(false);
    this.phase = 'done';
    if (this.timer !== null) clearInterval(this.timer);
    this.timer = null;
    const { front, next } = this.options;
    if (this.frontHandle !== null) front.video.cancelVideoFrameCallback?.(this.frontHandle);
    if (this.nextHandle !== null) next.video.cancelVideoFrameCallback?.(this.nextHandle);
    this.frontHandle = null;
    this.nextHandle = null;
    next.video.removeEventListener('seeked', this.onSeeked);
    next.video.removeEventListener('loadeddata', this.evaluate);
  }

  private unified(side: HandOverSide, seconds: number): number {
    return unifiedAt(side, seconds);
  }

  private watchFront(): void {
    const video = this.options.front.video;
    if (!video.requestVideoFrameCallback) return;
    this.frontHandle = video.requestVideoFrameCallback((_, metadata) => {
      this.frontHandle = null;
      if (this.phase === 'done') return;
      this.noteFront(this.unified(this.options.front, metadata.mediaTime));
      this.watchFront();
      this.evaluate();
    });
  }

  private watchNext(): void {
    const video = this.options.next.video;
    if (!video.requestVideoFrameCallback) return;
    this.nextHandle = video.requestVideoFrameCallback((_, metadata) => {
      this.nextHandle = null;
      if (this.phase === 'done') return;
      this.nextShown = this.unified(this.options.next, metadata.mediaTime);
      if (this.phase === 'seeking' && this.seekedAt !== null) this.park(this.nextShown);
      this.watchNext();
      this.evaluate();
    });
  }

  private readonly onSeeked = (): void => {
    if (this.phase !== 'seeking') return;
    this.seekedAt = Date.now();
    const { next } = this.options;
    // A frame presented on the way, close to where it was sent, is the decoded one.
    if (!next.video.requestVideoFrameCallback) {
      this.park(this.unified(next, next.video.currentTime));
    } else if (this.nextShown !== null && Math.abs(this.nextShown - this.target) <= EPSILON_MS) {
      this.park(this.nextShown);
    } else if (next.video.readyState >= 2) {
      // The target is a frame's start: that frame is decoded, callback or not.
      this.park(this.target);
    }
    this.evaluate();
  };

  private noteFront(shown: number): void {
    // The playhead at the start may lie inside a frame: no frame length is measured from it.
    if (this.seeded) {
      this.seeded = false;
      if (shown !== this.frontShown) this.frontShownAt = Date.now();
      this.frontShown = shown;
      return;
    }
    if (this.frontShown !== null && shown > this.frontShown) {
      this.frontSteps = [...this.frontSteps.slice(-1), shown - this.frontShown];
    }
    if (this.frontShown === null || shown !== this.frontShown) this.frontShownAt = Date.now();
    this.frontShown = shown;
  }

  /** The front's frame length, from its last two frames. */
  private frameMs(): number {
    // From the front's buffer, where it is known: frame callbacks skip frames (at twice the
    // speed often), and a frame length taken from them would open the window too wide.
    const buffered = this.options.front.player.frameLength;
    if (buffered > 0) return buffered * 1000;
    return this.frontSteps.length === 0 ? DEFAULT_FRAME_MS : Math.min(...this.frontSteps);
  }

  /** The moment on screen, unified. */
  private frontNow(): number {
    const { front } = this.options;
    if (!front.video.requestVideoFrameCallback) {
      this.noteFront(this.unified(front, front.video.currentTime));
    }
    const playhead = this.unified(front, front.video.currentTime);
    const shown = this.frontShown ?? playhead;
    // Frame callbacks stop now and then (100 ms and more on a busy page) while the picture plays
    // on: whole frames the playhead is past the last callback are frames on screen.
    const df = this.frameMs();
    if (playhead - shown >= df) return shown + Math.floor((playhead - shown) / df) * df;
    return shown;
  }

  private frontAdvancing(): boolean {
    return Date.now() - this.frontShownAt < Math.max(FROZEN_MS, 3 * this.frameMs());
  }

  /** Where the front's buffer ends, unified; the front can show nothing later than that. */
  private frontEnd(): number {
    const { front } = this.options;
    const ranges = front.player.buffered;
    if (!ranges || ranges.length === 0) return this.frontNow();
    return this.unified(front, ranges.end(ranges.length - 1));
  }

  private steerFront(): void {
    if (this.frontSteered) return;
    this.frontSteered = true;
    this.options.front.player.steer(true);
  }

  /**
   * Whether the next buffer grows in a burst (the cached group arriving) or at the clock's pace,
   * judged over PACE_WINDOW_MS; 'unknown' until a window has passed.
   */
  private pace(nextEnd: number): 'unknown' | 'burst' | 'live' {
    const at = Date.now();
    const sample = this.endSample;
    if (sample === null || at - sample.at < PACE_WINDOW_MS) {
      this.endSample ??= { at, end: nextEnd };
      return this.lastPace;
    }
    this.lastPace = nextEnd - sample.end > 1.5 * (at - sample.at) ? 'burst' : 'live';
    this.endSample = { at, end: nextEnd };
    return this.lastPace;
  }

  /** Holds the front on its frame (paused, never moved back). */
  private hold(): void {
    if (this.overdue) return;
    this.held = true;
    this.heldSince ??= Date.now();
    this.options.front.video.pause();
  }

  /** The hold is over: its time is counted. Does not play the front. */
  private unhold(): void {
    if (this.heldSince !== null) this.heldMs += Date.now() - this.heldSince;
    this.heldSince = null;
    this.held = false;
  }

  /** Sends the next picture to `target` (unified), the start of one of its frames. */
  private seekTo(target: number): void {
    const { next } = this.options;
    this.target = target;
    this.seekStartedAt = Date.now();
    this.seekedAt = null;
    this.nextShown = null;
    this.phase = 'seeking';
    // Inside the frame, so that rounding cannot land on the one before.
    next.video.currentTime = mediaAt(next, target + EPSILON_MS);
  }

  /** Held for HOLD_LIMIT_MS in all: the front plays on, and the hand-over is overdue. */
  private checkOverdue(): void {
    if (this.overdue) return;
    const now = Date.now();
    const held = this.heldMs + (this.heldSince === null ? 0 : now - this.heldSince);
    if (held < HOLD_LIMIT_MS) return;
    this.goOverdue();
  }

  /**
   * The change of places will not be lined up soon: the front was held as long as it may be, or
   * the next picture waits for a keyframe. The front plays on under its own player.
   */
  private goOverdue(): void {
    if (this.overdue) return;
    const now = Date.now();
    this.overdue = true;
    this.unhold();
    this.frontShownAt = now;
    // Back to its own player, let go patiently: it plays on and catches up with its own newest
    // frame by speed (PATIENT_RATE), never by a jump while it is said to be live, so the picture
    // on screen gets live again while the next one is decoded.
    this.catchUp(false);
    if (this.frontSteered) this.options.front.player.steer(false, true, true);
    this.frontSteered = false;
    this.options.onOverdue?.();
  }

  /** Plays the front faster, or at its own pace again. */
  private catchUp(on: boolean, toGo = 0): void {
    // Overdue, the front is its own player's again, which sets its rate (see checkOverdue).
    if (this.overdue && !this.frontSteered) return;
    const video = this.options.front.video;
    const at = Date.now();
    if (this.fastSince !== null) this.fastMs += at - this.fastSince;
    this.fastSince = null;
    let rate = 1;
    if (on && this.fastMs < CATCH_UP_MAX_MS) rate = CATCH_UP_RATE;
    else if (on && toGo / CATCH_UP_SLOW_RATE <= CATCH_UP_SLOW_MAX_MS) rate = CATCH_UP_SLOW_RATE;
    if (rate === CATCH_UP_RATE) this.fastSince = at;
    if (video.playbackRate !== rate) video.playbackRate = rate;
  }

  private ready(): void {
    this.finish();
    this.options.onReady();
  }

  private park(at: number): void {
    this.phase = 'parked';
    this.parkedAt = at;
    this.seekMs = Math.max(this.seekMs, Date.now() - this.seekStartedAt);
  }

  /**
   * The start of the next stream's frame at or after `at` (unified): its frames follow its
   * keyframes at its frame length. Where that is not known yet, `at` itself.
   */
  private frameStartFrom(at: number, frame: number): number {
    const { next } = this.options;
    const seconds = mediaAt(next, at);
    const keyframe = next.player.keyframeBefore(seconds);
    if (keyframe === null || frame <= 0) return at;
    const start = unifiedAt(next, keyframe);
    return start + Math.ceil((at - start) / frame - 1e-6) * frame;
  }

  /** What a seek to `at` (unified) in the next player is expected to cost, in milliseconds. */
  private seekCost(at: number): number {
    const { next } = this.options;
    const seconds = mediaAt(next, at);
    const keyframe = next.player.keyframeBefore(seconds);
    const fromKeyframe = keyframe === null ? 0 : Math.max(0, seconds - keyframe);
    return Math.max(this.seekMs, SEEK_BASE_MS + SEEK_MS_PER_SECOND * fromKeyframe);
  }

  private readonly evaluate = (): void => {
    if (this.phase === 'done' || !this.committed) return;
    this.checkOverdue();
    const { front, next } = this.options;
    const ranges = next.playable ? next.playable() : next.player.buffered;
    if (!ranges || ranges.length === 0) return;
    const nextStart = this.unified(next, ranges.start(0));
    const nextEnd = this.unified(next, ranges.end(ranges.length - 1));
    const frame = next.player.frameLength > 0 ? next.player.frameLength * 1000 : this.frameMs();
    const shown = this.frontNow();

    if (
      this.phase === 'idle' &&
      !this.frontFed &&
      nextStart >= this.frontEnd() - EPSILON_MS &&
      Math.abs(this.unified(next, next.video.currentTime) - nextStart) < frame / 2
    ) {
      // A reconnect whose new stream begins where the old picture ends (a camera restart): its
      // first frame is the one to show, and the playhead is on it already. No seek: it is
      // shown as soon as it is decoded, as Task 33 did.
      if (next.video.readyState < 2) return;
      this.seekStartedAt = Date.now();
      this.park(nextStart);
    }

    const df = this.frameMs();
    if (this.phase === 'idle') {
      // A keyframe of the next stream ahead of the front (one the camera was asked for, or the
      // next of its own) is a seek of one frame's decoding: go there, whatever else holds. Only
      // when it is within MAX_LEAD_MS of the front, or when the seek near the front would be
      // expensive: a front well behind a keyframe that is seconds off is lined up by the seek
      // that is cheap, not by waiting.
      const cost = this.seekCost(shown);
      const lead = Math.min(MAX_LEAD_MS, Math.max(MIN_LEAD_FRAMES * df, cost));
      const soonest = shown + MIN_LEAD_FRAMES * df + SEEK_BASE_MS;
      const keyframe = next.player.keyframeAfter(mediaAt(next, Math.max(soonest, nextStart)));
      const keyframeAt = keyframe === null ? null : unifiedAt(next, keyframe);
      if (
        keyframeAt !== null &&
        keyframeAt <= nextEnd - frame + EPSILON_MS &&
        (keyframeAt - shown <= MAX_LEAD_MS || cost >= EXPENSIVE_SEEK_MS)
      ) {
        this.seekTo(keyframeAt);
        return;
      }
      // Without one, a seek from a keyframe far behind decodes seconds of video beside the
      // picture on screen, and slows both. Once a seek was that slow, or the front was held as
      // long as it may be, none is tried again: the next keyframe is waited for instead.
      if (this.overdue || this.seekMs >= SLOW_SEEK_MS) {
        // The front plays on by its own rules meanwhile (patiently: never a jump while live).
        this.goOverdue();
        return;
      }
      // A frame of the next stream, at least a frame of the front's after the one on screen.
      let target = this.frameStartFrom(Math.max(shown + lead, nextStart), frame);
      if (target < shown + df - EPSILON_MS) target = this.frameStartFrom(shown + df, frame);
      const latest = nextEnd - frame;
      if (target > latest + EPSILON_MS) {
        // Not yet buffered that far. The cached group arrives in a burst: wait while the buffer
        // grows faster than the clock. One that grows at the clock's pace has its burst behind
        // it, and the front plays closer to the newest frame than the lead: go as far as there is.
        const pace = this.pace(nextEnd);
        if (latest < shown + df - EPSILON_MS) {
          // Nothing a frame past the front, and none will be while the front plays on at the
          // pace frames come (a front right at its newest frame). Hold it a moment instead.
          if (pace === 'live' && this.frontFed && !this.held) this.hold();
          return;
        }
        if (pace !== 'live') return;
        target = this.frameStartFrom(Math.max(latest - frame + EPSILON_MS, nextStart), frame);
        if (target > latest + EPSILON_MS) target = latest;
      }
      this.seekTo(target);
      return;
    }

    // A front with far to go plays faster; one held, about to change places, or not fed, does not.
    const to = this.phase === 'parked' ? this.parkedAt : this.target;
    // Never to less than CATCH_UP_CUSHION_MS behind its newest frame: the picture that takes
    // over plays as far behind as this one, and one without a cushion stalls.
    this.catchUp(
      !this.overdue &&
        this.frontFed &&
        !this.held &&
        to - shown > CATCH_UP_FROM_MS &&
        this.frontEnd() - shown > CATCH_UP_CUSHION_MS,
      to - shown,
    );

    if (this.phase === 'seeking') {
      if (
        this.seekedAt !== null &&
        Date.now() - this.seekedAt >= SEEKED_GRACE_MS &&
        next.video.readyState >= 2
      ) {
        this.park(this.target);
      } else {
        // The front is on the last frame from which the target can follow it: hold it there.
        if (!this.held && this.frontAdvancing() && this.target - shown < 2 * df - EPSILON_MS) {
          this.hold();
        }
        return;
      }
    }

    // Parked.
    const ahead = this.parkedAt - shown;
    if (!this.frontFed && this.frontEnd() < this.parkedAt - EPSILON_MS) {
      // The front's connection is over and it has nothing that far: the new picture now.
      this.ready();
      return;
    }
    if (ahead < df - EPSILON_MS) {
      // The front got there first (or the frame is within the one on screen). Again, from here.
      this.phase = 'idle';
      this.evaluate();
      return;
    }
    if (ahead < 3 * df - EPSILON_MS) {
      // On screen next: the front's next frame, or one or two after. Held or not.
      this.ready();
      return;
    }
    if (this.held) {
      // Further on than the front's next frame: let it play there.
      this.unhold();
      // It moves again: what it did not show while held is no stall.
      this.frontShownAt = Date.now();
      void front.video.play().catch(() => undefined);
      return;
    }
    if (!this.frontAdvancing()) this.ready();
  };
}
