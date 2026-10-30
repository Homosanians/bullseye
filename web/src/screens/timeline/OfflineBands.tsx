import type { CSSProperties } from 'react';
import { positionOf, spanOf, type ScaleView } from '../timeScale';
import { clipBands, labelTop, type OfflineBand } from './useOfflineBands';
import styles from './offlineBands.module.css';

/** The words' height down a standing scale (`--line-height-sm`). */
export const BAND_LABEL_PX = 16;
/** The room the words need along a scale on its side before a band is drawn as a thin row. */
export const BAND_LABEL_ALONG_PX = 48;

interface Drawn {
  band: OfflineBand;
  /** Pixels from the now end of the view: the drawn part, and the whole band. */
  top: number;
  size: number;
  wholeTop: number;
  wholeBottom: number;
}

/**
 * The gray bands where Bullseye or the camera was offline, under the scale's labels, footage and
 * marks, and never in the way of a press. The footage inside a band is cut out of it. A band's
 * words are drawn once, in the band's part that is on screen (owner: they follow the view and
 * are never repeated), on its largest visible piece where footage cut it.
 */
export function OfflineBands({
  bands,
  footage,
  view,
  height,
  inset,
  horizontal,
}: {
  bands: readonly OfflineBand[];
  footage: { startMs: number; endMs: number }[];
  view: ScaleView;
  /** The length of the scale's view, in pixels. */
  height: number;
  /** The space before the view's now end (the scale's inset). */
  inset: number;
  horizontal: boolean;
}) {
  if (height <= 0) return null;
  const bottomMs = view.topMs - spanOf(view);
  const labelPx = horizontal ? BAND_LABEL_ALONG_PX : BAND_LABEL_PX;
  const drawn: { piece: Drawn; label: string | null }[] = [];
  for (const band of bands) {
    const pieces: Drawn[] = [];
    for (const piece of clipBands([band], footage)) {
      if (piece.endMs <= bottomMs || piece.startMs >= view.topMs) continue;
      const wholeTop = positionOf(piece.endMs, view, height);
      const wholeBottom = positionOf(piece.startMs, view, height);
      const top = Math.max(0, wholeTop);
      pieces.push({
        band: piece,
        top,
        size: Math.max(1, Math.min(height, wholeBottom) - top),
        wholeTop,
        wholeBottom,
      });
    }
    // The words go on the piece with the most on screen, whichever piece `clipBands` gave them.
    let best: Drawn | undefined;
    for (const piece of pieces) if (best === undefined || piece.size > best.size) best = piece;
    for (const piece of pieces) drawn.push({ piece, label: piece === best ? band.label : null });
  }
  return (
    <>
      {drawn.map(({ piece, label }) => {
        const row = piece.size < labelPx;
        const along = labelTop(piece.wholeTop, piece.wholeBottom, 0, height, labelPx) - piece.top;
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
            data-row={row ? '' : undefined}
            style={place}
          >
            {label !== null && (
              <span
                className={styles.offlineBandLabel}
                data-testid="offline-band-label"
                style={row ? undefined : horizontal ? { right: along } : { top: along }}
              >
                {label}
              </span>
            )}
          </span>
        );
      })}
    </>
  );
}
