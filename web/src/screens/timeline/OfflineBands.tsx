import type { CSSProperties } from 'react';
import { positionOf, spanOf, type ScaleView } from '../timeScale';
import { InfoTip } from '../../components/InfoTip';
import type { GapDetail } from './gapBands';
import { clipBands, labelTop, type OfflineBand } from './useOfflineBands';
import styles from './offlineBands.module.css';

/** The words' height down a standing scale (`--line-height-sm`). */
export const BAND_LABEL_PX = 16;
/** The room the words need along a scale on its side before a band is drawn as a thin row. */
export const BAND_LABEL_ALONG_PX = 48;
/**
 * The room a gap's chip takes along a standing scale from the playhead (its margin and up to
 * three lines of "next" and a time in a narrow column), which a band's words keep out of.
 */
export const GAP_CHIP_ROOM_PX = 64;
/** Half the playhead's time pill across its line (`--size-badge`, with a little room), which the words keep out of too. */
export const PLAYHEAD_PILL_HALF_PX = 12;

/** A drawn piece of a band, in pixels from the now end of the view. */
export interface BandLayout {
  band: OfflineBand;
  /** The drawn part (clipped to the view). */
  top: number;
  size: number;
  /** The whole piece, on or off the view. */
  wholeTop: number;
  wholeBottom: number;
  /** The band's words on this piece (its largest on screen), or null. */
  label: string | null;
}

/**
 * Where the bands are drawn on a view `height` pixels long: the footage inside them cut out,
 * and only within `known` (where the coverage was read), so that footage just past the read window
 * is never covered. Each band's words go on its piece with the most on screen.
 */
export function layoutBands(
  bands: readonly OfflineBand[],
  footage: { startMs: number; endMs: number }[],
  known: { fromMs: number; toMs: number },
  view: ScaleView,
  height: number,
): BandLayout[] {
  if (height <= 0) return [];
  const fromMs = Math.max(known.fromMs, view.topMs - spanOf(view));
  const toMs = Math.min(known.toMs, view.topMs);
  const out: BandLayout[] = [];
  for (const band of bands) {
    const pieces: BandLayout[] = [];
    for (const piece of clipBands([band], footage)) {
      const startMs = Math.max(piece.startMs, fromMs);
      const endMs = Math.min(piece.endMs, toMs);
      if (endMs <= startMs) continue;
      const wholeTop = positionOf(piece.endMs, view, height);
      const wholeBottom = positionOf(piece.startMs, view, height);
      const top = positionOf(endMs, view, height);
      pieces.push({
        band: piece,
        top,
        size: Math.max(1, positionOf(startMs, view, height) - top),
        wholeTop,
        wholeBottom,
        label: null,
      });
    }
    let best: BandLayout | undefined;
    for (const piece of pieces) if (best === undefined || piece.size > best.size) best = piece;
    if (best !== undefined) best.label = band.label;
    out.push(...pieces);
  }
  return out;
}

/**
 * Where words `labelPx` long go in the visible part of a band (`visibleTop` to `visibleBottom`)
 * when they must keep out of `avoid` (a gap's chip and the playhead's pill): at `at` when clear
 * of it, else moved the least distance past it or before it that stays in the visible part; null
 * when neither fits.
 */
export function clearOf(
  at: number,
  labelPx: number,
  visibleTop: number,
  visibleBottom: number,
  avoid: { from: number; to: number } | null,
): number | null {
  if (avoid === null || at + labelPx <= avoid.from || at >= avoid.to) return at;
  const fits = (place: number) => place >= visibleTop && place + labelPx <= visibleBottom;
  const after = avoid.to;
  const before = avoid.from - labelPx;
  const options = [after, before].filter(fits);
  if (options.length === 0) return null;
  return options.reduce((best, place) =>
    Math.abs(place - at) < Math.abs(best - at) ? place : best,
  );
}

/** A stretch down a standing scale (pixels from the view's top) that a band's words keep out of. */
export interface Span {
  from: number;
  to: number;
}

/**
 * Where words `labelPx` long go in the visible part of a band when they must keep out of every
 * span of `avoid` (the pictures beside the band, the playhead's pill): at `at` when clear of them
 * all, else the nearest place just past or just before one of them that is clear of them all and
 * inside the visible part; null when there is none.
 */
export function clearOfEvery(
  at: number,
  labelPx: number,
  visibleTop: number,
  visibleBottom: number,
  avoid: readonly Span[],
): number | null {
  const usable = (place: number) =>
    place >= visibleTop &&
    place + labelPx <= visibleBottom &&
    avoid.every((span) => place + labelPx <= span.from || place >= span.to);
  const options = [at, ...avoid.flatMap((span) => [span.to, span.from - labelPx])].filter(usable);
  if (options.length === 0) return null;
  return options.reduce((best, place) =>
    Math.abs(place - at) < Math.abs(best - at) ? place : best,
  );
}

/** Half a time label's height down a standing scale (`--line-height-sm`, centred on its moment). */
export const TIME_LABEL_HALF_PX = 8;

/**
 * The place nearest `at` for words `labelPx` long in a gap between the scale's time labels (each
 * `TIME_LABEL_HALF_PX` either side of its `labelYs` moment), inside the visible part of a band and
 * clear of `avoid`; null when no gap has room. On the scale's side the words never hide a time label.
 */
export function gapBetween(
  at: number,
  labelPx: number,
  visibleTop: number,
  visibleBottom: number,
  labelYs: readonly number[],
  avoid: { from: number; to: number } | null,
): number | null {
  const edges = [...labelYs].sort((a, b) => a - b);
  const gaps: [number, number][] = [];
  let from = -Infinity;
  for (const y of edges) {
    gaps.push([from, y - TIME_LABEL_HALF_PX]);
    from = y + TIME_LABEL_HALF_PX;
  }
  gaps.push([from, Infinity]);
  let best: number | null = null;
  const consider = (place: number, start: number, end: number) => {
    if (place < start || place + labelPx > end) return;
    if (avoid !== null && place + labelPx > avoid.from && place < avoid.to) return;
    if (best === null || Math.abs(place - at) < Math.abs(best - at)) best = place;
  };
  for (const [gapStart, gapEnd] of gaps) {
    const start = Math.max(gapStart, visibleTop);
    const end = Math.min(gapEnd, visibleBottom);
    if (end - start < labelPx) continue;
    // Nearest to `at` in this gap, and either side of the chip where it lies in the gap.
    consider(Math.min(Math.max(at, start), end - labelPx), start, end);
    if (avoid !== null) {
      consider(avoid.to, start, end);
      consider(avoid.from - labelPx, start, end);
    }
  }
  return best;
}

/**
 * The gray of the bands, across the whole timeline body (the scale, its coverage line, the
 * marks' column and the pictures), under all of them and never in the way of a press.
 */
export function OfflineBandFills({
  layout,
  inset,
  horizontal,
}: {
  layout: readonly BandLayout[];
  /** The scale's room before the view's now end. */
  inset: number;
  horizontal: boolean;
}) {
  return (
    <>
      {layout.map((piece) => {
        const labelPx = horizontal ? BAND_LABEL_ALONG_PX : BAND_LABEL_PX;
        const place: CSSProperties = horizontal
          ? { right: piece.top + inset, width: piece.size }
          : { top: piece.top + inset, height: piece.size };
        return (
          <span
            key={piece.band.id}
            className={styles.offlineBand}
            data-testid="offline-band"
            data-kind={piece.band.kind}
            data-horizontal={horizontal ? '' : undefined}
            data-row={piece.size < labelPx ? '' : undefined}
            style={place}
          />
        );
      })}
    </>
  );
}

/**
 * The bands' words, once each, beside the coverage line: on the pictures' side while there are
 * pictures there (`side`), on the scale's side otherwise. They stay in the band's part on screen
 * as the view moves (`labelTop`), and keep out of a gap's chip (`chip`, the playhead's place and
 * the side the chip takes) where they share its column. Beside the pictures they never lie over
 * one (`pictures`): they move along the band clear of them, or to the scale's side.
 */
export function OfflineBandLabels({
  layout,
  height,
  inset,
  horizontal,
  side,
  chip,
  timeLabels = [],
  pictures = [],
  timeWords,
}: {
  layout: readonly BandLayout[];
  height: number;
  inset: number;
  horizontal: boolean;
  side: 'pictures' | 'scale';
  /** Where the time labels are (their moments, in pixels down the view): kept clear on the scale's side. */
  timeLabels?: readonly number[];
  /** The pictures beside a standing scale (their spans, in pixels down the view): never under the words. */
  pictures?: readonly Span[];
  /** The playhead on a standing scale, and whether a gap's chip beside it shares the words' column. */
  chip: { atPx: number; flip: boolean; chip?: boolean } | null;
  /** A moment's time of day, for the gap's details (`clock.minute`); without it the words are plain. */
  timeWords?: (ms: number) => string;
}) {
  const labelPx = horizontal ? BAND_LABEL_ALONG_PX : BAND_LABEL_PX;
  const avoid =
    chip === null
      ? null
      : chip.chip === false
        ? { from: chip.atPx - PLAYHEAD_PILL_HALF_PX, to: chip.atPx + PLAYHEAD_PILL_HALF_PX }
        : chip.flip
          ? { from: chip.atPx - GAP_CHIP_ROOM_PX, to: chip.atPx + PLAYHEAD_PILL_HALF_PX }
          : { from: chip.atPx - PLAYHEAD_PILL_HALF_PX, to: chip.atPx + GAP_CHIP_ROOM_PX };
  return (
    <>
      {layout.map((piece) => {
        if (piece.label === null) return null;
        const row = piece.size < labelPx;
        if (horizontal) {
          // On its side the words are centred along the band's part on screen by the box that spans
          // it (their width is the browser's to know); a thin row has them centred over it.
          return (
            <span
              key={piece.band.id}
              className={styles.offlineBandLabelTrack}
              data-side={side}
              data-row={row ? '' : undefined}
              style={{ right: piece.top + inset, width: piece.size }}
            >
              <span
                className={styles.offlineBandLabel}
                data-testid="offline-band-label"
                onPointerDown={stopPress}
              >
                <GapWords band={piece.band} label={piece.label} timeWords={timeWords} />
              </span>
            </span>
          );
        }
        let along = piece.top + piece.size / 2;
        let wordsSide = side;
        if (row) {
          // A thin row's words, level with its middle, never over a picture:
          // beside one, they go to the scale's side.
          const from = along - labelPx / 2;
          if (
            side === 'pictures' &&
            pictures.some((span) => from + labelPx > span.from && from < span.to)
          )
            wordsSide = 'scale';
        } else {
          const centre = labelTop(piece.wholeTop, piece.wholeBottom, 0, height, labelPx);
          const top = piece.top;
          const bottom = piece.top + piece.size;
          // Beside the pictures the words keep out of every one of them, in the band (owner,
          // 2026-11-03: a picture is whole or not drawn); where they cannot, on the scale's side.
          const besidePictures =
            side === 'pictures' && pictures.length > 0
              ? clearOfEvery(centre, labelPx, top, bottom, avoid ? [...pictures, avoid] : pictures)
              : undefined;
          if (besidePictures === null) wordsSide = 'scale';
          // On the scale's side the words lie among the time labels: in the nearest gap between them.
          const between =
            wordsSide === 'scale'
              ? gapBetween(centre, labelPx, top, bottom, timeLabels, avoid)
              : null;
          const clear = besidePictures ?? between ?? clearOf(centre, labelPx, top, bottom, avoid);
          // No room in the band beside the chip or the pill: just past them, still once and in view.
          along =
            clear ??
            (avoid === null || avoid.to + labelPx <= height
              ? (avoid?.to ?? 0)
              : avoid.from - labelPx);
        }
        return (
          <span
            key={piece.band.id}
            className={styles.offlineBandLabel}
            data-testid="offline-band-label"
            data-side={wordsSide}
            data-row={row ? '' : undefined}
            style={{ top: along + inset }}
            onPointerDown={stopPress}
          >
            <GapWords band={piece.band} label={piece.label} timeWords={timeWords} />
          </span>
        );
      })}
    </>
  );
}

/** A press on a band's words opens its details: it is not the scale's gesture. */
const stopPress = (event: { stopPropagation: () => void }) => {
  event.stopPropagation();
};

/** One line of a gap's details: its time (a span, or one minute) and what happened. */
export function detailLine(detail: GapDetail, timeWords: (ms: number) => string): string {
  const from = timeWords(detail.startMs);
  const to = timeWords(detail.endMs);
  return `${from === to ? from : `${from}–${to}`} ${detail.words}`;
}

/**
 * A gap's one label (several stacked "feels wrong"), which opens the list of
 * what happened in the gap, with times, on hover, focus or a tap (`InfoTip`).
 */
function GapWords({
  band,
  label,
  timeWords,
}: {
  band: OfflineBand;
  label: string;
  timeWords: ((ms: number) => string) | undefined;
}) {
  const details = band.details ?? [];
  if (timeWords === undefined || details.length === 0) return <>{label}</>;
  return (
    <InfoTip about={label} text={label} buttonLabel={`${label}. What happened`}>
      {details.map((detail) => detailLine(detail, timeWords)).join(' · ')}
    </InfoTip>
  );
}

/** The fills and the words together, as one scale draws them (and the tests see them). */
export function OfflineBands({
  bands,
  footage,
  known = { fromMs: -Infinity, toMs: Infinity },
  view,
  height,
  inset,
  horizontal,
  side = 'pictures',
  chip = null,
  timeLabels = [],
  pictures = [],
  timeWords,
}: {
  bands: readonly OfflineBand[];
  footage: { startMs: number; endMs: number }[];
  known?: { fromMs: number; toMs: number };
  view: ScaleView;
  height: number;
  inset: number;
  horizontal: boolean;
  side?: 'pictures' | 'scale';
  chip?: { atPx: number; flip: boolean } | null;
  timeLabels?: readonly number[];
  pictures?: readonly Span[];
  timeWords?: (ms: number) => string;
}) {
  const layout = layoutBands(bands, footage, known, view, height);
  return (
    <>
      <OfflineBandFills layout={layout} inset={inset} horizontal={horizontal} />
      <OfflineBandLabels
        layout={layout}
        height={height}
        inset={inset}
        horizontal={horizontal}
        side={side}
        chip={chip}
        timeLabels={timeLabels}
        pictures={pictures}
        {...(timeWords === undefined ? {} : { timeWords })}
      />
    </>
  );
}
