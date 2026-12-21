import {
  ChevronLeft,
  ChevronRight,
  Download,
  Pause,
  SkipBack,
  SquareArrowOutUpRight,
  StepBack,
  StepForward,
  Volume2,
} from 'lucide-react';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import player from '../screens/search/search.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const noop = () => undefined;

/** The bar of the clip, a third played, the event's span in the accent: as `ScrubBar` draws it. */
function Bar() {
  return (
    <div className={player.scrub} aria-hidden="true">
      <div className={player.scrubTrack}>
        <span className={player.scrubEvent} style={{ left: '25%', width: '40%' }} />
        <span className={player.scrubPlayed} style={{ width: '35%' }} />
      </div>
      <span className={player.scrubHandle} style={{ left: '35%' }} />
    </div>
  );
}

function IconButton({
  label,
  icon,
  play = false,
}: {
  label: string;
  icon: typeof Pause;
  play?: boolean;
}) {
  return (
    <button
      type="button"
      className={play ? `${player.playerButton} ${player.playerPlay}` : player.playerButton}
      aria-label={label}
      title={label}
      onClick={noop}
    >
      <Icon icon={icon} />
    </button>
  );
}

/** The player's controls as `ClipPlayer` draws them: its own classes, so the specimen is the real look. */
function RightControls() {
  return (
    <div className={player.player}>
      <div className={player.playerPaneHead}>
        <h3 className={player.playerPaneTitle} title="Gantry">
          Gantry
        </h3>
        <div className={player.playerHeader}>
          <IconButton label="Previous event ([)" icon={ChevronLeft} />
          <IconButton label="Next event (])" icon={ChevronRight} />
          <IconButton label="Download the clip as MP4" icon={Download} />
          <IconButton label="Open in the full timeline here" icon={SquareArrowOutUpRight} />
        </div>
      </div>
      <div className={player.playerVideo} />
      <div className={player.playerScrubRow}>
        <Bar />
        <span className={player.playerTime}>0:07 / 0:20</span>
      </div>
      <div className={player.playerBar}>
        <div className={player.playerGroup}>
          <IconButton label="Pause (Space)" icon={Pause} play />
          <IconButton label="Previous frame (,)" icon={StepBack} />
          <IconButton label="Next frame (.)" icon={StepForward} />
          <button type="button" className={player.playerButton} title="Playback speed 1×">
            1×
          </button>
        </div>
        <div className={player.playerGroup}>
          <IconButton label="Turn sound off" icon={Volume2} />
          <button
            type="button"
            className={`${player.playerButton} ${player.playerChip}`}
            title="High quality (main stream). Switch to LQ"
          >
            <span className={player.playerChipFace}>HQ</span>
          </button>
        </div>
      </div>
    </div>
  );
}

/**
 * The controls before 2026-11-06: five looks in one row, the clock on its own line, the way on
 * mixed in; and before 2026-11-27, the recording played on past the clip, its time past the length.
 */
function WrongControls() {
  return (
    <div className={player.player}>
      <h3 className={player.playerPaneTitle} title="Gantry">
        Gantry
      </h3>
      <div className={player.playerVideo} />
      <div className={player.playerScrubRow}>
        <Bar />
        <span className={player.playerTime}>0:23 / 0:12</span>
      </div>
      <p className={player.playerTime}>9:55:26 PM</p>
      <div className={styles.row}>
        <Button variant="primary" icon aria-label="Pause" title="Pause">
          <Icon icon={Pause} />
        </Button>
        <Button icon aria-label="Previous frame" title="Previous frame">
          <Icon icon={StepBack} />
        </Button>
        <Button icon aria-label="Next frame" title="Next frame">
          <Icon icon={StepForward} />
        </Button>
        <Button icon aria-label="Go to the event's start" title="Go to the event's start">
          <Icon icon={SkipBack} />
        </Button>
        <Select
          label="Playback speed"
          hideLabel
          value="1"
          options={[{ value: '1', label: '1×' }]}
          onChange={noop}
        />
        <SegmentedControl
          label="Picture quality"
          options={[
            { value: 'sub', label: 'LQ' },
            { value: 'main', label: 'HQ' },
          ]}
          value="main"
          onChange={noop}
        />
        <Button icon aria-label="Previous event" title="Previous event">
          <Icon icon={ChevronLeft} />
        </Button>
        <Button icon aria-label="Download clip" title="Download clip">
          <Icon icon={Download} />
        </Button>
        <Button variant="text" icon aria-label="Open in timeline" title="Open in timeline">
          <Icon icon={SquareArrowOutUpRight} />
        </Button>
      </div>
    </div>
  );
}

export function PlayerControlsSpecimen() {
  return (
    <DoDont
      good={{
        example: <RightControls />,
        why: "one look and one size, one playback row, the time beside the bar, the clip's and never past its length (playback stops at the clip's end), the way on in the header; with a mouse, the wheel over a control changes that control.",
      }}
      bad={{
        example: <WrongControls />,
        why: 'filled, boxed, bare, a dropdown and a segmented track in one row read as five kinds of control; the recording plays on past the clip, so the time runs past its length ("0:23 / 0:12"); the clock sits on its own line and the way on is mixed into playing; the wheel scrolls the page while over a control.',
      }}
    />
  );
}
