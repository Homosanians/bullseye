import { useLayoutEffect, useRef, useState } from 'react';
import { frameRect, type Rect } from './zoom';
import type { PrivacyMasks } from './privacyMasks';
import styles from './privacyMaskLayer.module.css';

/** Where a point of the picture (0 to 1) is drawn in the layer, in pixels. */
type Place = (point: { x: number; y: number }) => { x: number; y: number };

const sameRect = (a: Rect | null, b: Rect) =>
  a !== null && a.x === b.x && a.y === b.y && a.width === b.width && a.height === b.height;

/**
 * A camera's privacy masks over its picture, in opaque black in both themes: the
 * last child of the box that holds the picture, so it moves and scales with a digital zoom and
 * covers every picture in the box (live, recorded, held frames and keyframes). Placed by `place`
 * (the tile's zoom geometry, for every fit), or else on the frame of the box's first video fitted
 * as `fit` says. While the masks are not known (`null`) the whole box is covered, so no frame is
 * shown before its masks; with none, nothing is drawn. It never takes the pointer.
 */
export function PrivacyMaskLayer({
  masks,
  place,
  fit = 'contain',
}: {
  masks: PrivacyMasks | null;
  place?: Place;
  /** How the box's video is fitted, where no `place` is given. */
  fit?: 'contain' | 'cover';
}) {
  const layer = useRef<SVGSVGElement>(null);
  const placeNow = useRef(place);
  useLayoutEffect(() => {
    placeNow.current = place;
  });
  const [frame, setFrame] = useState<Rect | null>(null);
  const shown = masks === null || masks.length > 0;

  useLayoutEffect(() => {
    const element = layer.current;
    const box = element?.parentElement;
    if (!element || !box || !shown) return undefined;
    const measure = () => {
      let next: Rect;
      const put = placeNow.current;
      if (put) {
        const from = put({ x: 0, y: 0 });
        const to = put({ x: 1, y: 1 });
        next = { x: from.x, y: from.y, width: to.x - from.x, height: to.y - from.y };
      } else {
        const video = box.querySelector('video');
        const media =
          video && video.videoWidth > 0 && video.videoHeight > 0
            ? { width: video.videoWidth, height: video.videoHeight }
            : null;
        next = frameRect(fit, { width: box.clientWidth, height: box.clientHeight }, media);
      }
      setFrame((last) => (sameRect(last, next) ? last : next));
    };
    measure();
    // A new size of the box, or of the picture (another stream, the first frame): placed again.
    box.addEventListener('loadedmetadata', measure, true);
    box.addEventListener('resize', measure, true);
    if (typeof ResizeObserver === 'undefined') {
      return () => {
        box.removeEventListener('loadedmetadata', measure, true);
        box.removeEventListener('resize', measure, true);
      };
    }
    const observer = new ResizeObserver(measure);
    observer.observe(box);
    return () => {
      observer.disconnect();
      box.removeEventListener('loadedmetadata', measure, true);
      box.removeEventListener('resize', measure, true);
    };
  });

  if (!shown) return null;
  return (
    <svg
      ref={layer}
      className={styles.privacyMaskLayer}
      aria-hidden="true"
      data-testid="privacy-mask-layer"
      data-pending={masks === null ? '' : undefined}
    >
      {masks === null || frame === null ? (
        <rect x="0" y="0" width="100%" height="100%" className={styles.privacyMaskShape} />
      ) : (
        masks.map((mask, index) => (
          <polygon
            // A mask has no id here; its place in the list is its name.
            key={index}
            className={styles.privacyMaskShape}
            points={mask
              .map(
                (point) =>
                  `${String(frame.x + point.x * frame.width)},${String(frame.y + point.y * frame.height)}`,
              )
              .join(' ')}
          />
        ))
      )}
    </svg>
  );
}
