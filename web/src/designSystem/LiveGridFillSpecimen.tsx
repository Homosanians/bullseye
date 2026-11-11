import type { CSSProperties } from 'react';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/** A room of 480 x 160 px in 3 columns: 7 cameras, 3 rows of cells that fill it. */
const ROOM: CSSProperties = {
  width: 480,
  '--live-columns': 3,
  '--live-room': '160px',
  '--live-row-height': `${String((160 - 2 * 8) / 3)}px`,
} as CSSProperties;

/**
 * The faults the owner turned down (2026-11-11), drawn only as the counter-example: 16:9 tiles
 * narrower than the room's share (a strip on the right) in rows taller than the tiles (space
 * between the rows).
 */
const WRONG: CSSProperties = {
  gridTemplateColumns: 'repeat(3, 72px)',
  gridAutoRows: '52px',
};

/** Seven cameras in Live's own grid (`.liveGrid[data-whole-rows]`). */
function Room({ wrong = false }: { wrong?: boolean }) {
  return (
    <ul
      className={`${tile.liveGrid} ${styles.gridFillRoom}`}
      data-whole-rows=""
      aria-label={wrong ? 'Seven cameras with a strip and gaps' : 'Seven cameras in cells'}
      style={wrong ? { ...ROOM, ...WRONG } : ROOM}
    >
      {Array.from({ length: 7 }, (_, index) => (
        <li key={index}>
          <div className={wrong ? styles.gridFillTile : styles.gridFillCell}>{index + 1}</div>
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
        why: 'cells across the whole room, the rows equal and touching but for the gap, from the top left; the last row’s empty cells stay empty, and the picture in each cell follows Fit, Fill or Stretch.',
      }}
      bad={{
        example: <Room wrong />,
        why: '16:9 tiles that leave a strip on the right and space between the rows.',
      }}
    />
  );
}
