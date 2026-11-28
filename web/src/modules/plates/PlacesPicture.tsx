import { useState } from 'react';
import type { StaticPlace } from '../../api/types';
import styles from './plates.module.css';

/** The snapshot's width to ask for: the small one, cached by the browser for every place of the camera. */
export const PLACES_SNAPSHOT_WIDTH = 320;

/**
 * The learned places of one camera drawn on its snapshot (plates precision, Task 5;
 * design-system/components.md › On-screen text places): the camera's latest picture, small, with
 * an outline over each place, so the admin sees what Bullseye sets aside. The places are fractions
 * of the picture, so they are drawn in percent over it at its own shape. Nothing while the picture
 * is on its way, and nothing when there is none (a camera with no recording yet): each place's row
 * says where it is in words all the same.
 */
export function PlacesPicture({
  src,
  label,
  places,
}: {
  /** The camera's snapshot (`api.snapshotUrl(camera, PLACES_SNAPSHOT_WIDTH)`). */
  src: string;
  /** What the picture shows, in words: its accessible name. */
  label: string;
  places: readonly StaticPlace[];
}) {
  const [state, setState] = useState<'loading' | 'shown' | 'none'>('loading');
  if (state === 'none') return null;
  return (
    <figure
      className={styles.placesPicture}
      data-state={state}
      role="img"
      aria-label={label}
      aria-hidden={state === 'shown' ? undefined : true}
    >
      <img
        className={styles.placesPictureImage}
        src={src}
        alt=""
        onLoad={() => {
          setState('shown');
        }}
        onError={() => {
          setState('none');
        }}
      />
      {state === 'shown' &&
        places.map((place) => (
          <span
            key={place.id}
            className={styles.placeOutline}
            style={{
              left: `${String(place.box.x * 100)}%`,
              top: `${String(place.box.y * 100)}%`,
              width: `${String(place.box.width * 100)}%`,
              height: `${String(place.box.height * 100)}%`,
            }}
          />
        ))}
    </figure>
  );
}
