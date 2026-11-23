import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/** One second of a drag on a grid tile: a box per picture shown, as wide as it stays up. */
function SecondOfDrag({ pictures, label }: { pictures: number; label: string }) {
  return (
    <span className={styles.doDontSpecimen}>
      <span className={styles.trickSecond} role="img" aria-label={label}>
        {Array.from({ length: pictures }, (_, n) => (
          <span key={n} className={styles.trickFrame} />
        ))}
      </span>
      <span>{label}</span>
    </span>
  );
}

/**
 * The grid's drag preview is the cameras' own keyframes, decoded in the browser (owner,
 * 2026-11-11: "scrubbing by the handle is slow"), not a still the box makes for every moment.
 */
export function TrickPlaySpecimen() {
  return (
    <DoDont
      good={{
        example: <SecondOfDrag pictures={10} label="1 s of a drag: 10 keyframes" />,
        why: 'the recording’s own keyframes, decoded in the browser: ten moments a second, the next ones fetched in the drag’s direction, a moment within a keyframe’s span free. A camera the browser cannot decode keeps the stills.',
      }}
      bad={{
        example: <SecondOfDrag pictures={4} label="1 s of a drag: 4 stills" />,
        why: 'a still Bullseye makes for every moment (one ffmpeg run each, two at a time): four a second at best, and a fast hand outruns them.',
      }}
    />
  );
}
