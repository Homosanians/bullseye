import type { CSSProperties } from 'react';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/** A room of 480 x 160 px, 5 columns of 64 x 36 px tiles: 7 cameras leave room on every side. */
const ROOM: CSSProperties = {
  width: 480,
  '--live-columns': 5,
  '--live-rows': 2,
  '--live-row-height': '36px',
  '--live-tile-width': '64px',
  '--live-room': '160px',
} as CSSProperties;

/** The centring the owner turned down (2026-11-11), drawn only as the counter-example. */
const CENTRED: CSSProperties = { justifyContent: 'center', alignContent: 'center' };

/** Seven cameras in Live's own whole-rows grid (`.liveGrid[data-whole-rows]`). */
function Room({ centred = false }: { centred?: boolean }) {
  return (
    <ul
      className={`${tile.liveGrid} ${styles.gridAlignRoom}`}
      data-whole-rows=""
      aria-label={centred ? 'Seven cameras centred in the room' : 'Seven cameras from the top left'}
      style={centred ? { ...ROOM, ...CENTRED } : ROOM}
    >
      {Array.from({ length: 7 }, (_, index) => (
        <li key={index}>
          <div className={styles.gridAlignTile}>{index + 1}</div>
        </li>
      ))}
    </ul>
  );
}

export function LiveGridAlignSpecimen() {
  return (
    <DoDont
      good={{
        example: <Room />,
        why: 'the first camera in the top left corner, the rows under it, the last row filled from the left; the room left is on the right and at the bottom.',
      }}
      bad={{
        example: <Room centred />,
        why: 'the block centred in the room, empty bands above, under and beside it.',
      }}
    />
  );
}
