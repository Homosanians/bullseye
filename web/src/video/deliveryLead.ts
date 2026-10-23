/**
 * How far a live stream's newest buffered frame is behind real time, judged only from when the frames came in
 * (Task 73). A browser has no clock in common with the camera, but it can see how late frames came relative to
 * the best the connection did lately: for each frame that went into the buffer, `arrival - position` says how
 * long after its place on the stream's timeline it arrived, and the smallest such number over the last
 * `WINDOW_MS` is what a prompt delivery looks like. A buffer whose newest frame came in with that is current
 * (zero behind), however far the playhead is behind it; one whose newest frame came in later by more is behind
 * by the difference.
 *
 * So a camera that delivers in bursts (four seconds of frames in one go after four seconds of nothing) is not
 * behind once the burst is in: the end of the burst is the live moment. A connection that is slower than the
 * camera, or a long gap whose frames do not make up for it, is.
 */
export const LEAD_WINDOW_MS = 30_000;
/** Arrivals closer together than this share a sample: the window holds a few dozen samples, not one per frame. */
const BUCKET_MS = 250;

export class DeliveryLead {
  private samples: { at: number; lead: number }[] = [];

  /**
   * A frame went into the buffer, which now ends at `edge` seconds on the stream's timeline, at wall-clock
   * `nowMs`.
   */
  note(edge: number, nowMs: number): void {
    const lead = nowMs / 1000 - edge;
    const last = this.samples.at(-1);
    if (last !== undefined && nowMs - last.at < BUCKET_MS) {
      last.lead = Math.min(last.lead, lead);
    } else {
      this.samples.push({ at: nowMs, lead });
    }
    const oldest = nowMs - LEAD_WINDOW_MS;
    while (this.samples.length > 1 && (this.samples[0]?.at ?? nowMs) < oldest) this.samples.shift();
  }

  /**
   * The stream's time zero moved `deltaSeconds` later on the server's clock (the server's `shift`): a delivery that
   * is prompt now arrives that much later in the stream's own time than it did, so what was noted before is moved
   * the same way. Without it, the first burst after a re-anchor would look that late.
   */
  rebase(deltaSeconds: number): void {
    for (const sample of this.samples) sample.lead += deltaSeconds;
  }

  /**
   * How many seconds the buffer's newest frame is behind real time at `nowMs`; 0 when it is current or when
   * nothing is known yet. `edge` is where the buffer ends now.
   */
  behind(edge: number, nowMs: number): number {
    if (this.samples.length === 0) return 0;
    const best = Math.min(...this.samples.map((sample) => sample.lead));
    return Math.max(0, nowMs / 1000 - edge - best);
  }
}
