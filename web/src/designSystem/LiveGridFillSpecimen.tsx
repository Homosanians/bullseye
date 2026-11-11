import type { CSSProperties } from 'react';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/** A room of 480 x 160 px in 5 columns: 7 cameras, 2 rows, room left under them. */
const ROOM: CSSProperties = {
  width: 480,
  '--live-columns': 5,
  '--live-room': '160px',
} as CSSProperties;

/**
 * The faults the owner turned down (2026-11-11), drawn only as the counter-example: tiles
 * narrower than the room's share (a strip on the right) in rows taller than the tiles (space
 * between the rows).
 */
const WRONG: CSSProperties = {
  gridTemplateColumns: 'repeat(5, 56px)',
  gridAutoRows: '70px',
};

/** Seven cameras in Live's own grid (`.liveGrid[data-whole-rows]`). */
function Room({ wrong = false }: { wrong?: boolean }) {
  return (
    <ul
      className={`${tile.liveGrid} ${styles.gridFillRoom}`}
      data-whole-rows=""
      aria-label={wrong ? 'Seven cameras with a strip and gaps' : 'Seven cameras filling the width'}
      style={wrong ? { ...ROOM, ...WRONG } : ROOM}
    >
      {Array.from({ length: 7 }, (_, index) => (
        <li key={index}>
          <div className={styles.gridFillTile}>{index + 1}</div>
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
        why: 'equal columns across the whole width, 16:9 tiles, the rows touching but for the gap, from the top left; the last row from the left, the room left under it.',
      }}
      bad={{
        example: <Room wrong />,
        why: 'tiles narrower than their columns and rows taller than their tiles.',
      }}
    />
  );
}
