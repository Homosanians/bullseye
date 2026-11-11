import type { CSSProperties } from 'react';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/** A room of 480 x 160 px, 8 px gaps: 4 columns of 114 px tiles, 16:9, in 2 rows of 64 px. */
const ROOM: CSSProperties = {
  width: 480,
  '--live-columns': 4,
  '--live-room': '160px',
  '--live-row-height': `${String((((480 - 3 * 8) / 4) * 9) / 16)}px`,
} as CSSProperties;

/**
 * The fault the owner turned down (2026-11-11), drawn only as the counter-example: 1 column whose
 * cells are stretched to share the room's height, 7 thin full-width strips.
 */
const WRONG: CSSProperties = {
  '--live-columns': 1,
  '--live-row-height': `${String((160 - 6 * 8) / 7)}px`,
} as CSSProperties;

/** Seven cameras in Live's own grid (`.liveGrid[data-whole-rows]`). */
function Room({ wrong = false }: { wrong?: boolean }) {
  return (
    <ul
      className={`${tile.liveGrid} ${styles.gridFillRoom}`}
      data-whole-rows=""
      aria-label={wrong ? 'Seven cameras stretched to thin strips' : 'Seven cameras in 16:9 tiles'}
      style={wrong ? { ...ROOM, ...WRONG } : ROOM}
    >
      {Array.from({ length: 7 }, (_, index) => (
        <li key={index}>
          <div className={wrong ? styles.gridFillCell : styles.gridFillTile}>{index + 1}</div>
        </li>
      ))}
    </ul>
  );
}

export function LiveGridFillSpecimen() {
  return (
    <DoDont
      good={{
        example: <Room />,
        why: '16:9 tiles in equal columns across the whole width, the rows touching but for the gap, from the top left; the rest of the room is under the last row, and more rows than fit scroll.',
      }}
      bad={{
        example: <Room wrong />,
        why: 'cells stretched to share the room’s height in odd shapes: 1 column of 7 thin full-width strips (or tall portrait cells in 4 columns), the picture squashed on Stretch.',
      }}
    />
  );
}
