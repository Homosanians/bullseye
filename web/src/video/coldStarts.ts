/*
 * Turns for the first pictures of a page's live tiles. A tile that starts with nothing on screen
 * decodes its stream's cached group of pictures out of sight up to the live moment (mse.ts,
 * `startAt`): up to a whole group, which is seconds of video for a camera with a long one. Nine
 * of them at once share one decoder and all come late; taken a few at a time, the first ones come
 * sooner. A turn ends when the player's first picture is decoded, when it stops, or after
 * TURN_LIMIT_MS, whichever is first, so a player that never gets there holds nobody up.
 */

/** The longest one turn lasts. */
export const TURN_LIMIT_MS = 4000;

interface Waiter {
  go: () => void;
  order: number;
  seq: number;
}

export class ColdStarts {
  private running = 0;
  private readonly waiting: Waiter[] = [];
  private seq = 0;

  /** At most `limit` first pictures are decoded at once. */
  constructor(private readonly limit: number) {}

  /**
   * Asks for a turn: `go` is called when it is this one's (at once if there is room). Lower
   * `order` goes first among those waiting (a tile's place in the grid), then the one that asked
   * first. Returns the function that ends the turn, or gives up the wait; calling it twice is safe.
   */
  take(go: () => void, order = 0): () => void {
    let state: 'waiting' | 'running' | 'done' = 'waiting';
    let timer: ReturnType<typeof setTimeout> | null = null;
    const end = () => {
      if (state === 'done') return;
      if (state === 'running') {
        this.running--;
        if (timer !== null) clearTimeout(timer);
        timer = null;
        state = 'done';
        this.next();
        return;
      }
      state = 'done';
      const at = this.waiting.indexOf(waiter);
      if (at >= 0) this.waiting.splice(at, 1);
    };
    const waiter: Waiter = {
      order,
      seq: this.seq++,
      go: () => {
        if (state !== 'waiting') return;
        state = 'running';
        this.running++;
        timer = setTimeout(end, TURN_LIMIT_MS);
        go();
      },
    };
    this.waiting.push(waiter);
    this.next();
    return end;
  }

  private next(): void {
    while (this.running < this.limit && this.waiting.length > 0) {
      this.waiting.sort((a, b) => a.order - b.order || a.seq - b.seq);
      const waiter = this.waiting.shift();
      waiter?.go();
    }
  }
}
