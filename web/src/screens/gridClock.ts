/*
 * The shared playback clock of the grid in Playback (Task 68), and the rules that keep each
 * tile's recorded picture on it. All of it is plain, so it is tested alone; gridTile.ts is the
 * hook that applies it to a tile.
 *
 * One clock drives every tile. It stands at the moment that was picked until the first picture
 * is there (a clock that ran while the first files were fetched would start every tile behind
 * it), then runs at the playback rate. It never waits for a slow tile: a tile whose picture is
 * more than DRIFT_MS from the clock seeks to it, a little ahead by what its last start cost.
 */
import type { PlaybackSpeed } from './stepping';

/** A tile whose picture is further than this from the clock seeks to the clock. */
export const DRIFT_MS = 300;
/** The clock waits this long for a first picture, then runs from the moment picked. */
export const PENDING_GRACE_MS = 3000;
/** A tile that has just seeked is not corrected again for this long: its fetch is still on the way. */
export const SEEK_COOLDOWN_MS = 1500;
/** The most a seek is aimed ahead of the clock for what the last start cost. */
export const MAX_LATENCY_MS = 3000;
/** How often the clock is read: the tiles' reconciliation and the scroller's marker. */
export const TICK_MS = 250;

export type ClockStatus = 'pending' | 'running' | 'paused';

export class SharedClock {
  private at = 0;
  private since = 0;
  private current: PlaybackSpeed = 1;
  private state: ClockStatus = 'pending';
  private count = 0;
  private readonly listeners = new Set<() => void>();

  constructor(private readonly now: () => number = Date.now) {}

  /** Changes with every pick of a moment: a tile that sees a new one starts over at it. */
  get generation(): number {
    return this.count;
  }

  get status(): ClockStatus {
    return this.state;
  }

  get paused(): boolean {
    return this.state === 'paused';
  }

  get rate(): PlaybackSpeed {
    return this.current;
  }

  /** The moment the clock stands at now. */
  position(): number {
    if (this.state !== 'running') return this.at;
    return this.at + (this.now() - this.since) * this.current;
  }

  /** A moment was picked. A paused clock stays paused at it; otherwise it waits for a first picture. */
  start(atMs: number): void {
    this.count += 1;
    this.at = atMs;
    this.since = this.now();
    if (this.state !== 'paused') this.state = 'pending';
    this.emit();
  }

  /** The first picture is there, at `positionMs`: the clock runs from it. Only a waiting clock takes it. */
  anchor(positionMs: number): void {
    if (this.state !== 'pending') return;
    this.at = positionMs;
    this.since = this.now();
    this.state = 'running';
    this.emit();
  }

  /** Called on the tick: a clock that has waited too long for a picture runs from the moment picked. */
  settle(): void {
    if (this.state === 'pending' && this.now() - this.since >= PENDING_GRACE_MS) {
      this.anchor(this.at);
    }
  }

  pause(): void {
    if (this.state === 'paused') return;
    this.at = this.position();
    this.state = 'paused';
    this.emit();
  }

  resume(): void {
    if (this.state !== 'paused') return;
    this.since = this.now();
    this.state = 'running';
    this.emit();
  }

  setRate(rate: PlaybackSpeed): void {
    if (rate === this.current) return;
    this.at = this.position();
    this.since = this.now();
    this.current = rate;
    this.emit();
  }

  /** Told at each change of what the clock does (not at the passing of time). */
  readonly subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  private emit(): void {
    for (const listener of this.listeners) listener();
  }
}

/** What a tile knows when it asks whether its picture is where the clock is. */
export interface DriftInput {
  clockMs: number;
  /** The wall-clock time of the picture on screen, or null while there is none. */
  pictureMs: number | null;
  /** The recorded player's state: only a picture that plays is corrected. */
  playing: boolean;
  /** When the tile last seeked (a start counts), in the clock's real time; null if never. */
  lastSeekAt: number | null;
  nowMs: number;
  rate: number;
  /** What the tile's last start cost in real time. */
  latencyMs: number;
}

/**
 * Where the tile's picture is to seek to, or null when it is near enough or must be left alone:
 * not playing (loading, caught up with the live edge, failed or out of footage: a loop of seeks
 * would only hold a fetch back or hammer the box) or just seeked. The threshold grows with the
 * rate, since a picture that plays at 16 times is that far off after every tick.
 */
export function driftTarget(input: DriftInput): number | null {
  const { clockMs, pictureMs, playing, lastSeekAt, nowMs, rate, latencyMs } = input;
  if (!playing || pictureMs === null) return null;
  if (lastSeekAt !== null && nowMs - lastSeekAt < SEEK_COOLDOWN_MS) return null;
  if (Math.abs(clockMs - pictureMs) <= DRIFT_MS * Math.max(1, rate)) return null;
  return clockMs + Math.min(Math.max(0, latencyMs), MAX_LATENCY_MS) * rate;
}

/**
 * What a tile does about footage at the clock: stops where the camera has none (the player would
 * skip ahead on its own and then be pulled back), and joins when footage starts. `footage` is
 * null where the coverage does not say, and the player then decides.
 */
export function footageAction(
  footage: boolean | null,
  running: boolean,
): 'join' | 'leave' | 'none' {
  if (footage === false) return running ? 'leave' : 'none';
  return running ? 'none' : 'join';
}

/** The seek a tile makes to follow a pause, the speed or neither, each tick. */
export function reconcile(
  clock: { paused: boolean; rate: number },
  tile: { paused: boolean; speed: number; canPause: boolean },
): { pause: boolean; resume: boolean; speed: number | null } {
  return {
    pause: clock.paused && !tile.paused && tile.canPause,
    resume: !clock.paused && tile.paused,
    speed: tile.speed === clock.rate ? null : clock.rate,
  };
}
