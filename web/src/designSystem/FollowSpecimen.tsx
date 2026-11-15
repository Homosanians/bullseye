import { useLayoutEffect, useRef, useState } from 'react';
import { StatusDot } from '../components/StatusDot';
import { FollowBadge, FollowBracket } from '../screens/ptz/FollowLayer';
import { noteAutotrack } from '../screens/ptz/followWords';
import type { FollowControl } from '../screens/ptz/useFollow';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * Follow on Live (1k Task 10) on the design-system page: the real bracket, badge and Stop on a tile, and the end said once in
 * the badge's place, beside the counter-example.
 */

const noop = () => undefined;

/** A follow under way, as `useFollow` gives it, with Stop idle or busy. */
function following(stopping: boolean): FollowControl {
  return {
    following: true,
    label: 'person',
    target: { box: { x: 0.42, y: 0.25, width: 0.16, height: 0.6 }, matched: true },
    starting: false,
    stopping,
    start: noop,
    stop: noop,
    ended: null,
  };
}

const ENDED: FollowControl = {
  following: false,
  label: null,
  target: null,
  starting: false,
  stopping: false,
  start: noop,
  stop: noop,
  ended: { reason: 'lost', label: 'person', by: null, mine: false, id: 1 },
};

/** A tile's name and status, as `LiveTile` draws its caption. */
function Caption() {
  return (
    <figcaption className={tile.tileCaption} data-visible="">
      <span className={tile.tileName}>Yard</span>
      <span className={tile.tileState}>
        <StatusDot tone="success" />
        <span>Live</span>
      </span>
    </figcaption>
  );
}

/** A tile with the follow drawn on it, the bracket placed on the tile's own size. */
function FollowTile({ follow, name }: { follow: FollowControl; name: string }) {
  const figure = useRef<HTMLElement>(null);
  const [size, setSize] = useState({ width: 0, height: 0 });
  useLayoutEffect(() => {
    const element = figure.current;
    if (element) setSize({ width: element.clientWidth, height: element.clientHeight });
  }, []);
  return (
    <figure ref={figure} className={tile.tile} aria-label={name}>
      <Caption />
      {follow.target !== null && size.width > 0 && (
        <FollowBracket
          target={follow.target}
          label="person"
          place={(point) => ({ x: point.x * size.width, y: point.y * size.height })}
        />
      )}
      <FollowBadge deviceId="ds-follow" follow={follow} />
    </figure>
  );
}

/** The events socket's word of a follow a filter started (1k D13), for the grid tile beside the others. */
const RULE_TILE = 'ds-follow-rule';
noteAutotrack({
  cameraId: RULE_TILE,
  state: 'started',
  trackId: 'track-8',
  label: 'person',
  startedBy: 'filter',
  filterId: 'ds-dune',
  filterName: 'Dune people',
  at: '2026-11-15T08:00:00.000Z',
});

/** A grid tile of a follow a filter started: the badge says its rule, for every viewer. */
function RuleTile() {
  return (
    <figure className={tile.tile} aria-label="Gate, followed by a rule">
      <Caption />
      <FollowBadge deviceId={RULE_TILE} />
    </figure>
  );
}

function Right() {
  return (
    <div className={styles.stack}>
      <FollowTile follow={following(false)} name="Yard, following" />
      <FollowTile follow={following(true)} name="Yard, Stop pressed" />
      <FollowTile follow={ENDED} name="Yard, the follow ended" />
      <RuleTile />
    </div>
  );
}

/** The counter-example: a box on every object, and the state as lines under the picture. */
function Wrong() {
  const boxes = [
    { x: 0.08, y: 0.4, width: 0.22, height: 0.3 },
    { x: 0.42, y: 0.25, width: 0.16, height: 0.6 },
    { x: 0.7, y: 0.5, width: 0.2, height: 0.25 },
  ];
  return (
    <div className={styles.stack}>
      <figure className={tile.tile} aria-label="Yard, every object boxed">
        <Caption />
        {boxes.map((box) => (
          <span
            key={box.x}
            style={{
              position: 'absolute',
              left: `${String(box.x * 100)}%`,
              top: `${String(box.y * 100)}%`,
              width: `${String(box.width * 100)}%`,
              height: `${String(box.height * 100)}%`,
              outline: 'var(--border-width) solid var(--color-status-warning)',
            }}
          />
        ))}
      </figure>
      <p>Following the person (Stop)</p>
      <p>Lost the person; going back. (Dismiss)</p>
      <p>Following (rule 0192af7c3e)</p>
    </div>
  );
}

export function FollowSpecimen() {
  return (
    <DoDont
      good={{
        example: <Right />,
        why: 'a bracket on the target only, Following in the corner for every viewer, Stop beside it busy on the button, the end said once in the badge’s place, and a follow a filter started naming its rule in the same badge.',
      }}
      bad={{
        example: <Wrong />,
        why: 'boxes on every object, the follow’s state as lines under the picture, an end that waits to be dismissed, and a rule named by its id.',
      }}
    />
  );
}
