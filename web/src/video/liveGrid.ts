/*
 * What a grid of many live tiles needs besides the tiles: a limit on how many play at once,
 * a rule for when a tile counts as on screen, and one shared question about the session.
 */

/**
 * How many live streams one page plays at once. Each is a socket relayed by the control
 * host, a decoder in the browser and a few megabytes of buffer; 36 is six rows of six, the
 * largest wall the grid lays out on one screen. Only tiles on screen take a place, so the
 * limit shows only when more than this many are on screen together.
 *
 * The grid in Playback (Task 68) uses the same places: a tile that plays its camera's recording
 * keeps the place its live stream had, so at most this many tiles decode recordings at once. A
 * tile past the cap says "Not playing: paused to save bandwidth" and plays when another tile
 * leaves the screen (a phone has one column, so only the visible tiles count).
 */
export const MAX_LIVE_CONNECTIONS = 36;
/** A tile must be on screen for this long before it connects, so scrolling past opens nothing. */
export const SHOW_DELAY_MS = 250;
/** A tile off screen, or in a hidden tab, keeps its connection for this long in case it comes back. */
export const HIDE_DELAY_MS = 2000;
/** A camera the box has as offline is asked for its stream this often, not every second or two. */
export const OFFLINE_RETRY_MS = 30_000;
/** Tiles ask about the session at most this often between them. */
export const SESSION_CHECK_INTERVAL_MS = 5000;

/** Gives the place, or the spot in the line, back; `reorder` asks for it in another rank. */
export type Place = (() => void) & { reorder: (order: number) => void };

interface Asker {
  onChange: (granted: boolean) => void;
  order: number;
  granted: boolean;
}

/**
 * Hands out a fixed number of places, to the askers that come first in order. The order is
 * the tile's place in the grid: tiles come into view in whatever sequence the browser reports
 * them, and the ones left without a place must be the last ones of the grid, not scattered
 * over it. Askers of the same order are served as they came.
 */
export class ConnectionSlots {
  private askers: Asker[] = [];
  /** Places held by a heavier stream on top of a tile's own (a zoomed tile on main): see `reserve`. */
  private reserved = 0;

  constructor(readonly max: number = MAX_LIVE_CONNECTIONS) {}

  /**
   * Asks for a place. `onChange` is told at once whether there is one, and again whenever that
   * changes: a place comes free, or an asker earlier in order takes it. Returns the function
   * that gives the place, or the spot in the line, back.
   */
  request(onChange: (granted: boolean) => void, order = 0): Place {
    const asker: Asker = { onChange, order, granted: false };
    this.insert(asker);
    this.settle(asker);
    const release = (() => {
      const index = this.askers.indexOf(asker);
      if (index < 0) return;
      this.askers.splice(index, 1);
      this.settle(null);
    }) as Place;
    // Another rank for the same place (a tile kept open out of view ranks after those in view).
    release.reorder = (next) => {
      const index = this.askers.indexOf(asker);
      if (index < 0 || next === asker.order) return;
      this.askers.splice(index, 1);
      asker.order = next;
      this.insert(asker);
      this.settle(null);
    };
    return release;
  }

  /** Kept sorted; a newcomer goes behind those of its own order. */
  private insert(asker: Asker): void {
    const behind = this.askers.findIndex((other) => other.order > asker.order);
    this.askers.splice(behind < 0 ? this.askers.length : behind, 0, asker);
  }

  /**
   * Takes one more place for a tile that plays the main stream because it is zoomed (Task 76),
   * only if one is free: no tile loses its place for it. Null when the places are all in use.
   * The place is given back by the returned function; tiles that ask later find one less.
   */
  reserve(): (() => void) | null {
    if (this.askers.length + this.reserved >= this.max) return null;
    this.reserved += 1;
    let held = true;
    return () => {
      if (!held) return;
      held = false;
      this.reserved -= 1;
      this.settle(null);
    };
  }

  private capacity(): number {
    return this.max - this.reserved;
  }

  /** Tells every asker whose answer changed, those who lose a place first. `fresh` is told in any case. */
  private settle(fresh: Asker | null): void {
    const changed = this.askers.filter(
      (asker, index) => asker === fresh || asker.granted !== index < this.capacity(),
    );
    for (const asker of changed) asker.granted = this.askers.indexOf(asker) < this.capacity();
    for (const asker of changed) if (!asker.granted) asker.onChange(false);
    for (const asker of changed) if (asker.granted) asker.onChange(true);
  }
}

/**
 * Turns "is on screen" into "should be connected", late both ways: a tile connects after
 * SHOW_DELAY_MS on screen and lets go after HIDE_DELAY_MS off it.
 */
/**
 * The one tile of a grid whose main stream is opened out of sight. A tile that starts preparing
 * takes the place, and the tile that had it lets its prepared stream go: a pointer swept slowly
 * across a wall opens one main stream at a time, never one per tile.
 */
export class PreparedOne {
  private letGo: (() => void) | null = null;

  /** `letGo` is how this tile lets its prepared stream go; the tile before is told to. */
  take(letGo: () => void): void {
    if (this.letGo === letGo) return;
    const before = this.letGo;
    this.letGo = letGo;
    before?.();
  }

  /** This tile let its prepared stream go by itself. */
  release(letGo: () => void): void {
    if (this.letGo === letGo) this.letGo = null;
  }
}

export class Lingering {
  private active = false;
  private wanted = false;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private disposed = false;

  constructor(
    private readonly onChange: (active: boolean) => void,
    private readonly showDelayMs: number = SHOW_DELAY_MS,
    private readonly hideDelayMs: number = HIDE_DELAY_MS,
  ) {}

  set(wanted: boolean): void {
    if (this.disposed || wanted === this.wanted) return;
    this.wanted = wanted;
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
    if (wanted === this.active) return;
    this.timer = setTimeout(
      () => {
        this.timer = null;
        this.active = wanted;
        this.onChange(wanted);
      },
      wanted ? this.showDelayMs : this.hideDelayMs,
    );
  }

  dispose(): void {
    this.disposed = true;
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
  }
}

/**
 * One question for all tiles: "is the session still there?" Tiles that ask while a request
 * is on its way share it, and an answer is reused for SESSION_CHECK_INTERVAL_MS. Resolves
 * false when the session is gone, rejects when no answer came.
 */
export function sharedSessionCheck(
  ask: () => Promise<boolean>,
  intervalMs: number = SESSION_CHECK_INTERVAL_MS,
): () => Promise<boolean> {
  let pending: Promise<boolean> | null = null;
  let answer: { signedIn: boolean; at: number } | null = null;

  return () => {
    if (answer !== null && Date.now() - answer.at < intervalMs) {
      return Promise.resolve(answer.signedIn);
    }
    pending ??= ask().then(
      (signedIn) => {
        answer = { signedIn, at: Date.now() };
        pending = null;
        return signedIn;
      },
      (error: unknown) => {
        pending = null;
        throw error;
      },
    );
    return pending;
  };
}
