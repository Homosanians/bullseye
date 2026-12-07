import { Maximize, Minimize, Pause, Play, Scissors } from 'lucide-react';
import { useMemo, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { usePermissions } from '../api/permissions';
import type { StreamRole } from '../api/types';
import { PHONE_UPRIGHT_QUERY } from '../breakpoints';
import { Icon } from '../components/Icon';
import { useMediaQuery } from '../components/useMediaQuery';
import { useSettledSay } from '../components/useWheelNotches';
import { AddedToast, AddToCaseButton } from './cases/AddToCaseDialog';
import { ClipBar } from './timeline/ClipBar';
import clipStyles from './timeline/clipBar.module.css';
import type { RangeSession } from './timeline/useRangeSelect';
import { SegmentedControl } from '../components/SegmentedControl';
import type { ZoomStore } from '../video/zoomStore';
import type { PlaybackState } from '../video/recordedPlayer';
import type { LoadedCoverage } from './nextFootage';
import { useTime, type PlaybackView } from './playback';
import styles from './screens.module.css';
import { highQualityAt, lowQualityAt, qualitiesOf } from './scrollerTrack';
import { PlayheadControls } from './PlayheadControls';
import { ShortcutsHelp } from './ShortcutsHelp';
import { StageMenuButton } from './StageMenuButton';
import { useStageKeys, type StageKeyAction } from './stageKeys';
import {
  MINUTE,
  nearestPhoneSpeed,
  nextSpeed,
  PHONE_SPEEDS,
  readStep,
  SPEEDS,
  speedText,
  stepAlong,
  stepOf,
  wheelSpeedOf,
  STEPS,
  writeStep,
  type Neighbours,
  type PlaybackSpeed,
  type StepDirection,
  type StepId,
} from './stepping';
import { StageOverflow } from './StageOverflow';
import { EMPTY_SLOT, EVENTS_ROW, StageRow } from './StageRow';
import { StageQualityButton } from './StageControls';
import { StatsButton } from './StatsOverlay';
import { NO_FIGURE, useFullscreen, type FullscreenControl } from './useFullscreen';
import { useZoneClock } from './useZoneClock';
import { ZoomControl } from './ZoomControl';

/** The states in which there is a picture to pause or play. */
const PAUSABLE = new Set<PlaybackState>(['playing', 'paused', 'caughtUp', 'loading', 'ended']);

const SPEED_KEY = 'bullseye.playback.speed';
const DEFAULT_LAST_SPEED = 2;

/** The last speed but 1× this browser remembers, or 2×. Storage may be missing or full. */
function readLastSpeed(): number {
  try {
    const stored = Number(window.localStorage.getItem(SPEED_KEY));
    return SPEEDS.some((each) => each === stored && each !== 1) ? stored : DEFAULT_LAST_SPEED;
  } catch {
    return DEFAULT_LAST_SPEED;
  }
}

function writeLastSpeed(speed: number): void {
  try {
    window.localStorage.setItem(SPEED_KEY, String(speed));
  } catch {
    // Not remembered; it still holds for this visit.
  }
}

export const ONLY_LOW_HERE = 'Only low quality kept here';
export const ONLY_HIGH_HERE = 'Only high quality kept here';

export interface PlaybackControlsProps {
  name: string;
  figure: RefObject<HTMLElement | null>;
  /** The figure's full screen, kept by the tile across the live and Playback bars. */
  fullscreen?: FullscreenControl;
  playback: PlaybackView;
  /** The coverage on the scale: where it says low quality only, high quality is not offered. */
  coverage: LoadedCoverage | null;
  /** The picture's zoom; without one (the grid) there is no zoom control. */
  zoom?: ZoomStore;
  /** The streams the camera has; both, and the control offers the choice. */
  streams: readonly StreamRole[];
  /** The viewer chose a stream. */
  onQuality: (role: StreamRole) => void;
  /** Says a change in the grid's polite region. */
  announce?: (text: string) => void;
  /** The moment the address asks for: the capsule shows it until the picture has a time. */
  fallbackAt?: number | null;
  /** The recordings before and after the moment: the N and P keys go to them. */
  neighbours?: Neighbours | null;
  /** Back to live (the L key). */
  onLive?: () => void;
  /**
   * A Back to live button in the bar itself: for the grid on a phone held upright, whose time
   * scroller (and its LIVE pill) is put away in a sheet.
   */
  liveButton?: boolean;
  /** The camera of the one-camera view: with it, the bar offers "Add to case" (the grid has none). */
  caseCamera?: string;
  /**
   * The one-camera view selects clip ranges on its time scale: the Clip button, "Add to case"
   * and the I and O keys begin one, and its commit bar lies over the picture above this bar.
   */
  range?: RangeSession;
  /**
   * The one-camera view's speaker (`SpeakerButton size="bar"`), with the recording's sound: after
   * play/pause on a wide bar, before full screen in the phone's one row. The grid's bar has none.
   */
  speaker?: ReactNode;
  /**
   * One camera's phone row: the camera takes a voice (live's Hold to talk), or moves (live's PTZ).
   * Playback has neither, but keeps their slots, empty, so that the row's others never move.
   */
  talkSlot?: boolean;
  ptzSlot?: boolean;
  /** "Camera settings" (admins, `CameraSettingsButton`): a row of "⋯" on one camera's phone row. */
  settings?: ReactNode;
  /** The speeds of the menu on a computer: all of `SPEEDS` (to 128×), or the grid's, to 16×. */
  speeds?: readonly PlaybackSpeed[];
}

/**
 * The control bar in Playback: the time of the picture in its capsule, play and pause, the
 * step back and forward (each with a menu of steps: a frame to ten minutes; the two share one
 * step, remembered in this browser), the speed (a menu from 0.25× to 128×), LQ/HQ for the recorded
 * stream, the keys' help and full screen. With a mouse, the wheel over the speed or a step button
 * changes it, one value a notch. A place is left after the speed for "Download a clip". The keys
 * of the view (Space, the arrows, comma and full stop, brackets, L, N, P) act here.
 */
export function PlaybackControls({
  name,
  figure,
  fullscreen: fullscreenControl,
  playback,
  coverage,
  zoom,
  streams,
  onQuality,
  announce,
  fallbackAt = null,
  neighbours = null,
  onLive,
  liveButton = false,
  caseCamera,
  range,
  speaker,
  talkSlot = false,
  ptzSlot = false,
  settings,
  speeds = SPEEDS,
}: PlaybackControlsProps) {
  const clock = useZoneClock();
  const { has } = usePermissions();
  /** Clip ranges here: the one-camera view, for a user who may play back (and so make cases). */
  const clips = range !== undefined && caseCamera !== undefined && has('playback') ? range : null;
  const [added, setAdded] = useState<{ caseId: string; title: string } | null>(null);
  const cellAt = useTime(playback.time);
  const at = cellAt ?? fallbackAt;
  // The tile's full screen when it gives one: a bar that goes (live to Playback) does not end it.
  const own = useFullscreen(fullscreenControl ? NO_FIGURE : figure);
  const { supported: fullscreen, full, toggle: toggleFull } = fullscreenControl ?? own;
  const compact = useMediaQuery(PHONE_UPRIGHT_QUERY);
  const q = useMemo(() => qualitiesOf(coverage?.value ?? null, streams), [coverage, streams]);
  const asked = coverage === null ? null : { fromMs: coverage.fromMs, toMs: coverage.toMs };

  const highHere = at === null || highQualityAt(q, asked, at);
  const lowHere = at === null || lowQualityAt(q, asked, at);
  const picture = PAUSABLE.has(playback.state);
  const paused = playback.paused;

  const { t } = useTranslation();
  /** Back and forward share one step, remembered in this browser. */
  const [step, setStep] = useState<StepId>(readStep);
  const chooseStep = (id: StepId) => {
    setStep(id);
    writeStep(id);
  };
  const sayWheel = useSettledSay(announce);

  /** A step by an option of the menu, or by the one the button has. */
  const stepBy = (direction: StepDirection, id: StepId) => {
    const sign = direction === 'back' ? -1 : 1;
    const ms = stepOf(id).ms;
    if (ms === null) playback.stepFrame(direction);
    else playback.step(sign * ms);
  };
  /** The last speed but 1×: a click on the speed goes to it from 1×. Kept in this browser. */
  const [remembered, setLastSpeed] = useState<number>(readLastSpeed);
  // One this bar does not offer (64× remembered by the one-camera view, in the grid) is its nearest.
  const lastSpeed = speeds.some((each) => each === remembered)
    ? remembered
    : nextSpeed(remembered, 1, speeds);
  /** A new speed, said at once, or (`settled`) once the wheel has rested. */
  const setSpeed = (speed: number, settled = false) => {
    const next = speeds.find((each) => each === speed);
    if (next === undefined) return;
    if (next !== 1) {
      setLastSpeed(next);
      writeLastSpeed(next);
    }
    playback.setSpeed(next);
    const said = t('playerWheel.speed', { name, speed: speedText(next) });
    if (settled) sayWheel(said);
    else announce?.(said);
  };
  /**
   * The wheel over a speed button: the next speed of its list, kept at the ends. A speed the list
   * does not have (16× on the phone's list) goes to the nearest listed one that way, so no notch is lost.
   */
  const wheelSpeed = (list: readonly PlaybackSpeed[]) => (direction: 1 | -1) => {
    const next = wheelSpeedOf(playback.speed, direction, list);
    if (next !== playback.speed) setSpeed(next, true);
  };
  /** The wheel over either step button: the shared step one size larger (up) or smaller. */
  const wheelStep = (direction: 1 | -1) => {
    const next = stepAlong(step, direction);
    if (next === step) return;
    chooseStep(next);
    sayWheel(t('playerWheel.step', { name, step: stepOf(next).spoken }));
  };

  useStageKeys('playback', (action: StageKeyAction) => {
    switch (action.type) {
      case 'togglePause':
        if (!picture) return false;
        playback.togglePause();
        return true;
      case 'live':
        if (!onLive) return false;
        onLive();
        return true;
      case 'step':
        stepBy(action.direction, step);
        return true;
      case 'stepMinute':
        playback.step((action.direction === 'back' ? -1 : 1) * MINUTE);
        return true;
      case 'frame':
        playback.stepFrame(action.direction);
        return true;
      case 'speed':
        setSpeed(nextSpeed(playback.speed, action.direction === 'back' ? -1 : 1, speeds));
        return true;
      case 'nextRecording':
        if (neighbours?.next == null) return false;
        playback.jump(neighbours.next);
        return true;
      case 'previousRecording':
        if (neighbours?.previous == null) return false;
        playback.jump(neighbours.previous);
        return true;
      case 'stats':
        // The Stats button is the one that acts on it.
        return false;
      case 'clipStart':
      case 'clipEnd': {
        // While a range is selected its commit bar takes I and O (before this map does).
        if (clips === null || at === null) return false;
        if (action.type === 'clipStart') clips.startHere(at);
        else clips.endHere(at);
        return true;
      }
    }
  });

  const stepButton = (direction: StepDirection) => {
    const id = step;
    const option = stepOf(id);
    const back = direction === 'back';
    return (
      <StageMenuButton
        label={`${back ? 'Back' : 'Forward'} ${option.spoken} (hold or press Up for steps)`}
        title={`${back ? 'Back' : 'Forward'} ${option.label} (${back ? '←' : '→'})`}
        menuLabel={`${back ? 'Back' : 'Forward'} step`}
        options={STEPS.map((each) => ({ value: each.id, label: each.label }))}
        value={id}
        onPress={() => {
          stepBy(direction, id);
        }}
        onChoose={(picked) => {
          const chosen = STEPS.find((each) => each.id === picked);
          if (!chosen) return;
          chooseStep(chosen.id);
          stepBy(direction, chosen.id);
        }}
        onWheelStep={wheelStep}
      >
        {back ? '−' : '+'}
        {option.short}
      </StageMenuButton>
    );
  };

  const speedButton = (
    <StageMenuButton
      label={`Playback speed, ${speedText(playback.speed)} (hold or press Up for speeds)`}
      title={`Playback speed ${speedText(playback.speed)}, click for ${speedText(playback.speed === 1 ? lastSpeed : 1)} ([ slower, ] faster)`}
      menuLabel="Playback speed"
      options={speeds.map((each) => ({ value: String(each), label: speedText(each) }))}
      value={String(playback.speed)}
      onPress={() => {
        // A click toggles between normal speed and the last other one.
        setSpeed(playback.speed === 1 ? lastSpeed : 1);
      }}
      onChoose={(picked) => {
        setSpeed(Number(picked));
      }}
      onWheelStep={wheelSpeed(speeds)}
    >
      {speedText(playback.speed)}
    </StageMenuButton>
  );
  /**
   * The speed on a phone held upright: on the row,
   * showing the speed; a tap opens a menu of the phone's four. A speed it does not offer (a key
   * chose it) shows as the nearest one it does; its name and tooltip say the real speed, and then no
   * row of the menu is checked.
   */
  const phoneSpeed = nearestPhoneSpeed(playback.speed);
  const phoneSpeedButton = (
    <StageMenuButton
      label={`Playback speed, ${speedText(playback.speed)}`}
      title={`Playback speed ${speedText(playback.speed)}`}
      menuLabel="Playback speed"
      options={PHONE_SPEEDS.map((each) => ({ value: String(each), label: speedText(each) }))}
      value={String(playback.speed)}
      pressOpens
      alignToRoom
      onChoose={(picked) => {
        setSpeed(Number(picked));
      }}
      onWheelStep={wheelSpeed(PHONE_SPEEDS)}
    >
      {speedText(phoneSpeed)}
    </StageMenuButton>
  );
  // Where there is no picture to pause the place stays, so that the buttons after it never move.
  const playButton = picture ? (
    <button
      type="button"
      className={styles.stageButton}
      aria-label={paused ? 'Play' : 'Pause'}
      title={paused ? 'Play (Space)' : 'Pause (Space)'}
      onClick={playback.togglePause}
    >
      <Icon icon={paused ? Play : Pause} />
    </button>
  ) : (
    <span className={styles.stageButton} aria-hidden="true" />
  );
  // On a phone the row never has a hole: Play stands there, disabled,
  // while there is no picture to play or pause.
  const phonePlayButton = picture ? (
    playButton
  ) : (
    <button
      type="button"
      className={styles.stageButton}
      aria-label="Play"
      title="Nothing to play here"
      disabled
    >
      <Icon icon={Play} />
    </button>
  );
  const fullButton = fullscreen && (
    <button
      type="button"
      className={styles.stageButton}
      aria-label={full ? 'Leave full screen' : 'Full screen'}
      title={full ? 'Leave full screen' : 'Full screen'}
      onClick={toggleFull}
    >
      <Icon icon={full ? Minimize : Maximize} />
    </button>
  );
  /** Clip, then "Add to case": the first of the end group (the first of the tray of "⋯" on a phone). */
  const clipButton = clips !== null && (
    <button
      type="button"
      className={`${styles.stageButton} ${clipStyles.entry}`}
      aria-label="Clip"
      title="Select a clip on the timeline (I, O)"
      aria-pressed={clips.range !== null}
      disabled={at === null && clips.range === null}
      onClick={() => {
        if (clips.range !== null) clips.cancel();
        else if (at !== null) clips.enter(at);
      }}
    >
      <Icon icon={Scissors} />
    </button>
  );
  const caseButton = caseCamera !== undefined && (
    <AddToCaseButton
      cameraId={caseCamera}
      cameraName={name}
      playheadMs={at}
      stream={playback.role}
      className={styles.stageButton}
      onSelect={
        clips !== null
          ? () => {
              // With a range on the scale, the range goes to a case; else a range begins.
              if (clips.range !== null) clips.ask();
              else if (at !== null) clips.enter(at);
            }
          : undefined
      }
    />
  );
  const caseButtons = (
    <>
      {clipButton}
      {caseButton}
    </>
  );
  const zoomControl = zoom && <ZoomControl name={name} store={zoom} announce={announce} />;
  const hasBoth = streams.includes('main') && streams.includes('sub');
  const qualityControl = hasBoth && (
    <SegmentedControl
      label="Picture quality"
      options={[
        {
          value: 'sub',
          label: (
            <span title={lowHere ? undefined : ONLY_HIGH_HERE} data-only={lowHere ? undefined : ''}>
              LQ
            </span>
          ),
          ariaLabel: lowHere
            ? 'Low quality (sub stream)'
            : `Low quality (sub stream), ${ONLY_HIGH_HERE.toLowerCase()}`,
          disabled: !lowHere,
        },
        {
          value: 'main',
          label: (
            <span
              title={highHere ? undefined : ONLY_LOW_HERE}
              data-only={highHere ? undefined : ''}
            >
              HQ
            </span>
          ),
          ariaLabel: highHere
            ? 'High quality (main stream)'
            : `High quality (main stream), ${ONLY_LOW_HERE.toLowerCase()}`,
          disabled: !highHere,
        },
      ]}
      value={playback.role}
      onChange={onQuality}
    />
  );
  const time = (
    <span className={styles.stageTime}>
      {/* The widest the time can be is held in hidden text under it (CSS), so it never grows. */}
      <span className={styles.stageClock} data-widest="00:00:00 MM">
        {at !== null && <time dateTime={new Date(at).toISOString()}>{clock.clock(at)}</time>}
      </span>
      <span className={styles.stagePaused} data-widest="Paused">
        {paused ? <span>Paused</span> : null}
      </span>
    </span>
  );
  /**
   * One camera on a phone held upright: one row of controls under the picture,
   * with no name row. Back a step, play/pause, forward a step and the speed stand in a capsule on
   * the scroller's playhead line (PlayheadControls; first in the row where there is no scroller),
   * then the row of five, as live (StageRow): the speaker, Hold to talk's and PTZ's slots kept
   * empty, LQ/HQ (its sheet) and "⋯" (its sheet: clip, case, full screen, the event filter, camera
   * settings, Debug and Help). The zoom button is not shown (a pinch zooms) but stays mounted, so
   * that the level is still said.
   */
  const phoneStage = compact && caseCamera !== undefined;

  return (
    <>
      {clips !== null && caseCamera !== undefined && clips.range !== null && (
        <ClipBar
          session={clips}
          clock={clock}
          cameraId={caseCamera}
          cameraName={name}
          stream={playback.role}
          playheadMs={() => playback.time.value ?? fallbackAt}
          onAdded={setAdded}
        />
      )}
      {clips !== null && (
        <AddedToast
          added={added}
          onDismiss={() => {
            setAdded(null);
          }}
        />
      )}
      {phoneStage ? (
        <StageRow
          name={name}
          speaker={speaker}
          talk={talkSlot ? EMPTY_SLOT : undefined}
          ptz={ptzSlot ? EMPTY_SLOT : undefined}
          quality={
            hasBoth && (
              <StageQualityButton
                value={playback.role}
                onChange={onQuality}
                unavailable={{
                  ...(highHere ? {} : { main: ONLY_LOW_HERE }),
                  ...(lowHere ? {} : { sub: ONLY_HIGH_HERE }),
                }}
              />
            )
          }
          more={[
            { id: 'clip', label: 'Clip', held: clipButton },
            { id: 'case', label: 'Add to case', held: caseButton },
            ...(fullscreen
              ? [{ id: 'full', label: full ? 'Leave full screen' : 'Full screen', run: toggleFull }]
              : []),
            { id: EVENTS_ROW, label: 'Events on the timeline' },
            { id: 'settings', label: 'Camera settings', held: settings },
            ...(zoom === undefined
              ? []
              : [{ id: 'debug', label: 'Debug', held: <StatsButton mode="playback" /> }]),
            { id: 'help', label: 'Help', held: <ShortcutsHelp mode="playback" /> },
          ]}
        >
          {zoomControl && <span hidden>{zoomControl}</span>}
          <span className="sr-only">{time}</span>
          {/* On the scroller's playhead line when it stands there, else first in the row. */}
          <PlayheadControls full={full}>
            {stepButton('back')}
            {phonePlayButton}
            {stepButton('forward')}
            {phoneSpeedButton}
          </PlayheadControls>
        </StageRow>
      ) : (
        <div
          className={styles.stageBar}
          role="toolbar"
          aria-label={`Controls of ${name}`}
          data-overlay=""
        >
          {time}
          {playButton}
          {speaker}
          {stepButton('back')}
          {stepButton('forward')}
          {/* The phone's four speeds on a phone held upright, the grid's bar too. */}
          {compact ? phoneSpeedButton : speedButton}
          {liveButton && onLive && (
            <button
              type="button"
              className={styles.stageLive}
              title="Back to live (L)"
              onClick={onLive}
            >
              Back to live
            </button>
          )}
          <StageOverflow>
            {caseButtons}
            {zoom !== undefined && <StatsButton mode="playback" />}
            <ShortcutsHelp mode="playback" />
            {zoomControl}
            {qualityControl}
            {/* A phone held upright has its full screen button on one camera's row; the grid's has none. */}
            {!compact && fullButton}
          </StageOverflow>
        </div>
      )}
    </>
  );
}
