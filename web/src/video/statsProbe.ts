/*
 * What the browser can tell about a picture, for the stats overlay (Task 88: measure,
 * do not alter). Nothing here touches a player: a tally the streams add to, and a probe that
 * listens to a `<video>` element from outside.
 */

/** The bytes a live stream received and the connections it lost. The streams add to it; a count costs nothing. */
export class NetworkTally {
  private received = 0;
  private lost = 0;

  /** `count` bytes arrived. */
  bytes(count: number): void {
    this.received += count;
  }

  /** A connection ended and is being made again. */
  reconnect(): void {
    this.lost += 1;
  }

  read(): { bytes: number; reconnects: number } {
    return { bytes: this.received, reconnects: this.lost };
  }
}

/** The part of a video element the probe reads. */
export interface ProbedVideo extends EventTarget {
  readonly currentTime: number;
  readonly paused: boolean;
  readonly seeking: boolean;
  readonly videoWidth: number;
  readonly videoHeight: number;
  readonly buffered: {
    readonly length: number;
    start(index: number): number;
    end(index: number): number;
  };
  getVideoPlaybackQuality?: () => { totalVideoFrames: number; droppedVideoFrames: number };
}

export interface VideoReading {
  /** Frames the browser decoded and showed per second since the last reading; null before two readings a second apart. */
  decodedFps: number | null;
  /** Frames the browser dropped, and all it was given, since this element began; null where the browser cannot say. */
  droppedFrames: number | null;
  totalFrames: number | null;
  /** Seconds of video buffered ahead of the playhead. */
  bufferAheadSeconds: number | null;
  width: number;
  height: number;
  /** Times the picture ran out of video while it played, and for how long in all (ms), since the overlay was opened. */
  stalls: number;
  stallMs: number;
  /** The last stall: when it began (ms since the epoch) and how long it lasted; a stall that has not ended counts up to now. */
  lastStall: { atMs: number; durationMs: number } | null;
}

/** A reading closer than this to the last one repeats the last fps. */
const MIN_FPS_WINDOW_MS = 900;

/**
 * Watches one video element: stalls from `waiting` and `playing`, frames from `getVideoPlaybackQuality()`, the buffer
 * from `buffered`. The live tile swaps its two elements at a hand-over: `attach` moves the probe to the one in front,
 * and the counts go on.
 */
export class VideoProbe {
  private video: ProbedVideo | null = null;
  private stalls = 0;
  private stallMs = 0;
  private last: { atMs: number; durationMs: number } | null = null;
  private waitingSince: number | null = null;
  private lastFrames: { atMs: number; shown: number } | null = null;
  private lastFps: number | null = null;

  constructor(private readonly now: () => number = Date.now) {}

  private readonly onWaiting = () => {
    // A seek waits for its picture too, and a paused picture is not starved: neither is a stall.
    if (this.video?.seeking === true || this.video?.paused === true) return;
    this.waitingSince ??= this.now();
  };

  private readonly onPlaying = () => {
    this.endStall();
  };

  private readonly onSeeking = () => {
    this.waitingSince = null;
  };

  private endStall(): void {
    if (this.waitingSince === null) return;
    const durationMs = Math.max(0, this.now() - this.waitingSince);
    this.stalls += 1;
    this.stallMs += durationMs;
    this.last = { atMs: this.waitingSince, durationMs };
    this.waitingSince = null;
  }

  /** Listens to `video` (null: to none). The same element again changes nothing. */
  attach(video: ProbedVideo | null): void {
    if (video === this.video) return;
    this.detach();
    this.video = video;
    this.lastFrames = null;
    this.lastFps = null;
    if (video === null) return;
    video.addEventListener('waiting', this.onWaiting);
    video.addEventListener('playing', this.onPlaying);
    video.addEventListener('seeking', this.onSeeking);
  }

  private detach(): void {
    const video = this.video;
    if (video === null) return;
    video.removeEventListener('waiting', this.onWaiting);
    video.removeEventListener('playing', this.onPlaying);
    video.removeEventListener('seeking', this.onSeeking);
    // The element that stood in front went away mid-stall: the stall belongs to the picture that was, and is not counted.
    this.waitingSince = null;
    this.video = null;
  }

  /** Stops listening. */
  dispose(): void {
    this.detach();
  }

  read(): VideoReading {
    const video = this.video;
    const now = this.now();
    let dropped: number | null = null;
    let total: number | null = null;
    if (video !== null && typeof video.getVideoPlaybackQuality === 'function') {
      const quality = video.getVideoPlaybackQuality();
      dropped = quality.droppedVideoFrames;
      total = quality.totalVideoFrames;
      const shown = total - dropped;
      const before = this.lastFrames;
      if (before === null) {
        this.lastFrames = { atMs: now, shown };
      } else if (now - before.atMs >= MIN_FPS_WINDOW_MS) {
        this.lastFps = Math.max(0, ((shown - before.shown) * 1000) / (now - before.atMs));
        this.lastFrames = { atMs: now, shown };
      }
    }
    let ahead: number | null = null;
    if (video !== null) {
      const at = video.currentTime;
      for (let index = 0; index < video.buffered.length; index += 1) {
        if (video.buffered.start(index) <= at + 0.05 && video.buffered.end(index) >= at) {
          ahead = Math.max(0, video.buffered.end(index) - at);
          break;
        }
      }
      ahead ??= 0;
    }
    const open = this.waitingSince === null ? null : Math.max(0, now - this.waitingSince);
    return {
      decodedFps: this.lastFps,
      droppedFrames: dropped,
      totalFrames: total,
      bufferAheadSeconds: ahead,
      width: video?.videoWidth ?? 0,
      height: video?.videoHeight ?? 0,
      stalls: this.stalls + (open === null ? 0 : 1),
      stallMs: this.stallMs + (open ?? 0),
      lastStall:
        this.waitingSince !== null && open !== null
          ? { atMs: this.waitingSince, durationMs: open }
          : this.last,
    };
  }
}
