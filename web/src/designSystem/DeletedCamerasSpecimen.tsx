import { DeletedCamerasGroup } from '../screens/live/DeletedCameras';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const NOW = Date.parse('2026-11-23T10:00:00Z');

/** patterns/live-timeline.md, Deleted cameras in Playback. */
export function DeletedCamerasSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <DeletedCamerasGroup
            at={NOW}
            cameras={[
              { cameraId: 'nvt-3', name: 'nvt-3', deletedAt: '2026-11-20T08:00:00Z' },
              { cameraId: 'bakery', name: 'Bakery', deletedAt: '2026-11-16T08:00:00Z' },
            ]}
          />
        ),
        why: 'in Playback, a group of its own under the grid: each name opens its footage at the grid’s moment, for playback and export only.',
      }}
      bad={{
        example: (
          <p className={styles.caption}>
            Gate, Dune, nvt-3 (offline), Bakery (offline): live tiles of cameras that no
            longer exist.
          </p>
        ),
        why: 'deleted cameras as more tiles of the live grid, offline for ever, with a LIVE that leads nowhere.',
      }}
    />
  );
}
