/*
 * What a grid of many live tiles needs besides the tiles: a limit on how many play at once,
 * a rule for when a tile counts as on screen, and one shared question about the session.
 */

/**
 * How many live streams one page plays at once. Each is a socket relayed by the control
 * host, a decoder in the browser and a few megabytes of buffer; 36 is six rows of six, the
 * largest wall the grid lays out on one screen. Only tiles on screen take a place, so the
 * limit shows only when more than this many are on screen together.
 */
export const MAX_LIVE_CONNECTIONS = 36;
/** A tile must be on screen for this long before it connects, so scrolling past opens nothing. */
export const SHOW_DELAY_MS = 250;
/** A tile off screen, or in a hidden tab, keeps its connection for this long in case it comes back. */
export const HIDE_DELAY_MS = 2000;
/** Tiles ask about the session at most this often between them. */
export const SESSION_CHECK_INTERVAL_MS = 5000;

/** Hands out a fixed number of places. Whoever asks while all are taken waits in line. */
export class ConnectionSlots {
  private readonly holders = new Set<(granted: boolean) => void>();
  private readonly line: ((granted: boolean) => void)[] = [];

  constructor(readonly max: number = MAX_LIVE_CONNECTIONS) {}

  /**
   * Asks for a place. `onChange` is told at once whether there is one, and again when one
   * comes free. Returns the function that gives the place, or the spot in the line, back.
   */
  request(onChange: (granted: boolean) => void): () => void {
    if (this.holders.size < this.max) {
      this.holders.add(onChange);
      onChange(true);
    } else {
      this.line.push(onChange);
      onChange(false);
    }
    return () => {
      const waiting = this.line.indexOf(onChange);
      if (waiting >= 0) this.line.splice(waiting, 1);
      if (!this.holders.delete(onChange)) return;
      const next = this.line.shift();
      if (!next) return;
      this.holders.add(next);
      next(true);
    };
  }
}

/**
 * Turns "is on screen" into "should be connected", late both ways: a tile connects after
 * SHOW_DELAY_MS on screen and lets go after HIDE_DELAY_MS off it.
 */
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
