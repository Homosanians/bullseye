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

/**
 * A box's key from what it is, not where it falls in the list: its track (and which tracker), or
 * its label and place. The same object keeps its node from frame to frame.
 */
function keyOf(kind: BoxKind, box: TraceBox, track: number): string {
  if (track !== 0) return `${kind === 'weak' ? 'weak' : 'track'}-${String(track)}`;
  return `${kind}-${box.label}-${String(box.x1)}-${String(box.y1)}-${String(box.x2)}-${String(box.y2)}`;
}

/**
 * Each box of the frame once, by its verdict; the detector's boxes with none are kept as seen.
 * A detection under Least score is judged twice: by the camera's tracker (dashed, "under Least
 * score…") and, when the camera keeps weak ones, by the weak tracker. With the weak layer on, the
 * weak tracker's verdict replaces its twin; with it off, the camera tracker's dashed box stays.
 */
export function frameBoxes(
  frame: FrameTrace,
  { weak = false }: { weak?: boolean } = {},
): OverlayBox[] {
  const weakBoxes: OverlayBox[] = [];
  if (weak) {
    for (const record of frame.weakTracker) {
      for (const box of record.boxes ?? []) {
        const track = box.track || (record.track ?? 0);
        weakBoxes.push({
          key: keyOf('weak', box, track),
          kind: 'weak',
          box,
          stage: record.stage,
          code: record.code,
          track,
        });
      }
    }
  }
  const out: OverlayBox[] = [];
  const add = (kind: BoxKind, box: TraceBox, stage: string, code: string, track: number) => {
    if (weakBoxes.some((twin) => sameBox(twin.box, box))) return;
    if (out.some((drawn) => sameBox(drawn.box, box))) return;
    out.push({ key: keyOf(kind, box, track), kind, box, stage, code, track });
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
  // The weak tracker's boxes with no twin (the layer is off: none).
  const weakOnly = frame.weakTracker.flatMap((record) => record.boxes ?? []);
  for (const box of frame.detector?.boxes ?? []) {
    if (weakBoxes.some((twin) => sameBox(twin.box, box))) continue;
    if (weakOnly.some((one) => sameBox(one, box))) continue;
    add('kept', box, 'detector', 'detected', box.track);
  }
  return [...out, ...weakBoxes];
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
