import type { TraceBox } from '../../api/types';
import type { FrameTrace, StripTrack } from './replayTrace';

/*
 * What the overlay draws for one frame, worked out from the frame's records alone: the motion
 * cells, and each box once, by the verdict on it. The detector's record lists every box, and the
 * same boxes come again in the checks', the tracker's and the weak tracker's records with what
 * each did with them; a box is drawn from its verdict, and from the detector's list only when no
 * verdict came for it.
 */

/** The motion grid: 16 columns by 9 rows (`MotionSample`). */
export const MOTION_COLUMNS = 16;
export const MOTION_ROWS = 9;

/**
 * The changed cells of a motion record, 16 by 9 bits in 18 bytes as base64, cell `row * 16 +
 * column` at bit `cell & 7` of byte `cell >> 3`. Empty when there are none or the bytes are not
 * whole.
 */
export function decodeCells(cells: string | undefined): { column: number; row: number }[] {
  if (cells === undefined || cells === '') return [];
  let bytes: string;
  try {
    bytes = atob(cells);
  } catch {
    return [];
  }
  if (bytes.length < (MOTION_COLUMNS * MOTION_ROWS) / 8) return [];
  const out: { column: number; row: number }[] = [];
  for (let cell = 0; cell < MOTION_COLUMNS * MOTION_ROWS; cell += 1) {
    if ((bytes.charCodeAt(cell >> 3) & (1 << (cell & 7))) !== 0) {
      out.push({ column: cell % MOTION_COLUMNS, row: Math.floor(cell / MOTION_COLUMNS) });
    }
  }
  return out;
}

/** The tracker's verdicts that keep a box: it matched a track or started one. */
const KEPT_CODES: readonly string[] = ['matched_high', 'matched_low', 'started'];

export type BoxKind = 'kept' | 'dropped' | 'weak';

/** A box to draw: its place and score, what was done with it (`stage` and `code`), and its track (0: none). */
export interface OverlayBox {
  key: string;
  kind: BoxKind;
  box: TraceBox;
  stage: string;
  code: string;
  track: number;
}

const sameBox = (a: TraceBox, b: TraceBox) =>
  a.x1 === b.x1 && a.y1 === b.y1 && a.x2 === b.x2 && a.y2 === b.y2 && a.label === b.label;

/** Each box of the frame once, by its verdict; the detector's boxes with none are kept as seen. */
export function frameBoxes(frame: FrameTrace): OverlayBox[] {
  const out: OverlayBox[] = [];
  const add = (kind: BoxKind, box: TraceBox, stage: string, code: string, track: number) => {
    out.push({ key: String(out.length), kind, box, stage, code, track });
  };
  for (const record of frame.dropped) {
    for (const box of record.boxes ?? []) add('dropped', box, record.stage, record.code, 0);
  }
  for (const record of frame.tracker) {
    const kept = KEPT_CODES.includes(record.code);
    for (const box of record.boxes ?? []) {
      add(
        kept ? 'kept' : 'dropped',
        box,
        record.stage,
        record.code,
        kept ? box.track || (record.track ?? 0) : 0,
      );
    }
  }
  for (const record of frame.weakTracker) {
    for (const box of record.boxes ?? []) {
      add('weak', box, record.stage, record.code, box.track || (record.track ?? 0));
    }
  }
  for (const box of frame.detector?.boxes ?? []) {
    if (out.some((drawn) => sameBox(drawn.box, box))) continue;
    add('kept', box, 'detector', 'detected', box.track);
  }
  return out;
}

/** Where a track stands at a moment: confirmed, reported, both or neither (times in the same clock). */
export function trackStateAt(
  tracks: readonly StripTrack[],
  track: number,
  weak: boolean,
  atMs: number,
): { confirmed: boolean; reported: boolean } {
  const found = tracks.find((one) => one.track === track && one.weak === weak);
  return {
    confirmed: found?.confirmedMs != null && found.confirmedMs <= atMs,
    reported: found?.reportedMs != null && found.reportedMs <= atMs,
  };
}
