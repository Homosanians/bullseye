import { CameraDots } from '../screens/live/CameraDots';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';

/** One camera on a phone held upright, the second of four, its dots at the picture's foot. */
function SwipeTile() {
  return (
    <figure className={tile.tile} aria-label="Dune, camera 2 of 4">
      <CameraDots count={4} index={1} visible />
    </figure>
  );
}

/** The wrong one: a pager standing up the side, as if up and down switched the camera. */
function VerticalTile() {
  return (
    <figure className={tile.tile} aria-label="Dune, the wrong pager">
      <ol
        className={tile.cameraDots}
        aria-label="Camera 2 of 4"
        data-shown=""
        style={{
          flexDirection: 'column',
          left: 'auto',
          right: 'var(--space-2)',
          bottom: '50%',
          translate: '0 50%',
        }}
      >
        {[0, 1, 2, 3].map((at) => (
          <li key={at} className={tile.cameraDot} aria-current={at === 1 ? 'true' : undefined} />
        ))}
      </ol>
    </figure>
  );
}

/** Swipe between cameras on a phone held upright. */
export function CameraSwipeSpecimen() {
  return (
    <DoDont
      good={{
        example: <SwipeTile />,
        why: "a mostly sideways drag of the picture goes to the next or the previous camera in the grid's order, the dots show where it is for 1.5 s; Playback keeps its moment, live stays live.",
      }}
      bad={{
        example: <VerticalTile />,
        why: 'a vertical scroll that switches camera: up and down is the page scrolling, so a drag steeper than 30 degrees never leaves the camera.',
      }}
    />
  );
}
