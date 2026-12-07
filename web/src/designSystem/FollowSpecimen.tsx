import { Focus, Joystick, Target } from 'lucide-react';
import { useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { CameraFollowRule } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { StatusDot } from '../components/StatusDot';
import { Switch } from '../components/Switch';
import { FollowBadge, FollowBracket } from '../screens/ptz/FollowLayer';
import { noteAutotrack } from '../screens/ptz/followWords';
import { ZonesNotice, ZonesStatus } from '../screens/ptz/ZonesStatus';
import type { FollowControl } from '../screens/ptz/useFollow';
import ptz from '../screens/ptz/ptz.module.css';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * Follow on Live on the design-system page: the real bracket, badge and Stop on a tile, and the end said once in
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
function FollowTile({
  follow,
  name,
  deviceId = 'ds-follow',
  autoFollow = null,
}: {
  follow: FollowControl;
  name: string;
  deviceId?: string;
  autoFollow?: CameraFollowRule | null;
}) {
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
      <FollowBadge deviceId={deviceId} follow={follow} autoFollow={autoFollow} />
    </figure>
  );
}

/** The events socket's word of a follow a filter started, for the grid tile beside the others. */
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

/*
 * The pick mode and the auto-follow status (the word "Follow" looked like an autotrack switch, off at every open).
 */

const EVERYTHING: CameraFollowRule = {
  filterId: null,
  filterName: null,
  ruleId: null,
  on: false,
  filters: [],
  covers: true,
  waitingForReturn: false,
  everything: true,
};

const IDLE: FollowControl = { ...ENDED, ended: null };

/** A follow Usera started from Live, as the events socket says it, for the status line's "started by". */
const ANNA_TILE = 'ds-follow-usera';
noteAutotrack({
  cameraId: ANNA_TILE,
  state: 'started',
  trackId: 'track-4',
  label: 'person',
  startedBy: 'person',
  by: 'Usera',
  at: '2026-11-16T08:00:00.000Z',
});

/** The bar's pick button as `PtzBarControls` draws it, off as the page opens. */
function PickButton() {
  const { t } = useTranslation('core');
  return (
    <button
      type="button"
      className={tile.stageButton}
      aria-pressed={false}
      aria-label={t('liveFollow.toggle')}
      title={t('liveFollow.toggleHint')}
    >
      <Icon icon={Target} />
    </button>
  );
}

function PickRight() {
  return (
    <div className={styles.stack}>
      <PickButton />
      <FollowTile
        follow={IDLE}
        name="Yard, nothing followed"
        deviceId="ds-follow-idle"
        autoFollow={EVERYTHING}
      />
      <FollowTile
        follow={following(false)}
        name="Yard, following what Usera picked"
        deviceId={ANNA_TILE}
        autoFollow={EVERYTHING}
      />
    </div>
  );
}

/** The counter-example: an on/off switch named Follow, and a status line that says the badge again with a Stop of its own. */
function PickWrong() {
  return (
    <div className={styles.stack}>
      <Switch label="Follow" checked={false} onChange={noop} />
      <p>
        <Icon icon={Focus} /> Follow
      </p>
      <p>Following everything, Following: person (Stop)</p>
    </div>
  );
}

export function FollowPickSpecimen() {
  return (
    <DoDont
      good={{
        example: <PickRight />,
        why: 'Pick a target with the Target icon, a mode of a click that is off whenever the page opens; in the badge’s place, without opening PTZ, a chip says what Follow automatically is set to; while a follow runs the badge says Following once, with Stop, and beside it only the target and who started it.',
      }}
      bad={{
        example: <PickWrong />,
        why: 'a toggle named Follow that looks like an on/off switch for autotrack, always off although automatic following runs, and a status that says Following again beside the badge and carries a second Stop.',
      }}
    />
  );
}

/*
 * A camera that can't find its way home (it stayed away for hours, its zones paused, with no word on Live).
 */

/** The wide live bar's start, as `StageControls` draws it: the time, then the zones' status beside it. */
function StuckBar({ resumeAt }: { resumeAt: number | null }) {
  return (
    <div className={tile.stageBar}>
      <span className={tile.stageTime}>
        <time>14:03:10</time>
      </span>
      <ZonesStatus away={{ resumeAt, busy: false, onHome: noop }} />
    </div>
  );
}

/**
 * The one-camera view of a camera whose position is unknown, said off the picture: on a wide bar a status beside the time,
 * "Zones resume in 1:23" counting down (or "Zones paused", the dot alone on a narrow bar), that opens the reason and It's home,
 * resume zones; on a phone held
 * upright a warning dot on PTZ, and the opened PTZ controls' line with the same words and action.
 */
function StuckRight() {
  const [resumeAt] = useState(() => Date.now() + 83_000);
  return (
    <div className={styles.stack}>
      {/* Drawn as a wide bar's (no tile container): the page's column is narrower than a laptop's stage. */}
      <figure
        className={tile.tile}
        style={{ containerType: 'normal' }}
        aria-label="Front door, its zones paused"
      >
        <Caption />
        <StuckBar resumeAt={resumeAt} />
      </figure>
      {/* A bar under 880 px: the dot alone, the words its name, its tooltip and its popover's first line. */}
      <figure className={tile.tile} aria-label="Front door, its zones paused with no idle time">
        <Caption />
        <StuckBar resumeAt={null} />
      </figure>
      <figure className={tile.tile} aria-label="Front door on a phone, PTZ opened">
        <Caption />
        <div className={ptz.ptzOverlay}>
          <ZonesNotice away={{ resumeAt, busy: false, onHome: noop }} />
        </div>
        <div className={tile.stageBar}>
          <button
            type="button"
            className={tile.stageButton}
            aria-label="PTZ, zones paused"
            aria-pressed
            data-marked=""
          >
            <Icon icon={Joystick} />
            <StatusDot tone="warning" className={tile.stageButtonMark} />
          </button>
        </div>
      </figure>
    </div>
  );
}

/**
 * The counter-example: the zones' status drawn over the picture, a chip under the camera's name with
 * its button inside, covering the camera's own clock.
 */
function StuckWrong() {
  return (
    <div className={styles.stack}>
      <figure className={tile.tile} aria-label="Front door, the zones status over the picture">
        <Caption />
        <div className={ptz.followGroup} data-rule="">
          <span className={`${tile.pictureBadge} ${ptz.followChip}`}>
            Zones resume in 1:23
            <Button variant="secondary" onClick={noop}>
              It’s home, resume zones
            </Button>
          </span>
        </div>
      </figure>
    </div>
  );
}

export function FollowStuckSpecimen() {
  return (
    <DoDont
      good={{
        example: <StuckRight />,
        why: 'off the picture: beside the time on the bar, “Zones resume in 1:23” counting down to when Bullseye resumes the zones by itself (“Zones paused” with no idle time), its press opening the reason and It’s home, resume zones; on a phone a warning dot on PTZ, the line and the action in the opened PTZ controls.',
      }}
      bad={{
        example: <StuckWrong />,
        why: 'zones status drawn over the picture: a chip under the camera’s name, over the camera’s own clock, with its button inside; or the state said twice, or a camera silently stuck away, its zones paused for hours with no word on Live.',
      }}
    />
  );
}
