import { Joystick, Maximize, Minimize, Pause, Play } from 'lucide-react';
import { useId, useRef, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import type { StreamRole } from '../api/types';
import { PHONE_UPRIGHT_QUERY } from '../breakpoints';
import { BottomSheet } from '../components/BottomSheet';
import { Icon } from '../components/Icon';
import { ListMenu } from '../components/ListMenu';
import { SegmentedControl } from '../components/SegmentedControl';
import { StatusDot, type StatusTone } from '../components/StatusDot';
import { useMediaQuery } from '../components/useMediaQuery';
import type { ZoomStore } from '../video/zoomStore';
import styles from './screens.module.css';
import { ShortcutsHelp } from './ShortcutsHelp';
import { StageOverflow } from './StageOverflow';
import { EVENTS_ROW, StageRow } from './StageRow';
import { StatsButton } from './StatsOverlay';
import { useStageKeys } from './stageKeys';
import { PtzBarControls, ptzBarHasControls } from './ptz/PtzBarControls';
import { CENTRE_HINT } from './ptz/ptzText';
import type { PtzControl } from './ptz/usePtz';
import { zonesPausedText } from './ptz/FollowStatus';
import { ZonesStatus, type StuckAway } from './ptz/ZonesStatus';
import { NO_FIGURE, useFullscreen, type FullscreenControl } from './useFullscreen';
import { useNow } from './useNow';
import { useZoneClock } from './useZoneClock';
import { LiveStepButton, liveStep } from './LiveStepButton';
import { PlayheadControls } from './PlayheadControls';
import { MINUTE, readStep, stepOf, type StepId } from './stepping';
import { ZoomControl } from './ZoomControl';

export interface StageQuality {
  /** The stream shown large: `main` is HQ, `sub` LQ. */
  value: StreamRole;
  onChange: (role: StreamRole) => void;
  /**
   * The picture fell back to the other stream: the choice stays selected with a warning mark,
   * the reason on its tooltip and description (never a sentence under the name).
   */
  fallback?: StageFallback;
}

export interface StageFallback {
  /** Why, in plain words: "Main stream couldn't start. Showing the sub stream." */
  reason: string;
  /** Asks for the chosen stream again; the chosen option picked again calls it. None where a retry cannot help. */
  retry?: () => void;
  /**
   * Said by the dot alone (a main stream slow to start: the hand-over goes on by itself): its reason
   * stays on the option's tooltip, description and the switch's name, never a line over the picture.
   */
  quiet?: boolean;
}

/** A fallback's reason as the switch says it: the reason, and how to retry where a retry can help. */
export function fallbackWhy(quality: StageQuality): string | undefined {
  const { fallback } = quality;
  if (fallback === undefined) return undefined;
  return fallback.retry
    ? `${fallback.reason} Pick ${STREAM_SHORT[quality.value]} again to retry.`
    : fallback.reason;
}

/** The LQ/HQ switch of the bar, the same in the wide live bar and one camera's phone row. */
export function QualitySwitch({
  quality,
  inTray,
}: {
  quality: StageQuality;
  /** Drawn as in the tray (true) or in the bar (false) whatever the screen: the design system's specimens. */
  inTray?: boolean;
}) {
  const { fallback } = quality;
  // A touch screen has no tooltip: in the tray of a phone held upright the reason is a line under
  // the switch, never in the tile's caption.
  const phone = useMediaQuery(PHONE_UPRIGHT_QUERY);
  const compact = inTray ?? phone;
  const why = fallbackWhy(quality);
  const marked = (role: StreamRole) => why !== undefined && quality.value === role;
  const control = (
    <SegmentedControl
      label="Picture quality"
      options={(['sub', 'main'] as const).map((role) => ({
        value: role,
        label: STREAM_SHORT[role],
        ariaLabel: STREAM_WORDS[role],
        mark: marked(role),
        title: marked(role) ? why : undefined,
        description: marked(role) ? why : undefined,
      }))}
      value={quality.value}
      onChange={quality.onChange}
      onReselect={() => fallback?.retry?.()}
    />
  );
  if (!compact || why === undefined || fallback?.quiet === true) return control;
  return (
    <span className={styles.qualityWithWhy}>
      {control}
      {/* The switch's description says it to a screen reader: once, not twice. */}
      <span className={styles.qualityWhy} aria-hidden="true" data-testid="quality-why">
        {why}
      </span>
    </span>
  );
}

/**
 * LQ/HQ in one camera's phone row: a button showing the quality chosen ("HQ"), a fallback's warning
 * dot in its corner. A press opens a `BottomSheet` "Quality" of High quality and Low quality, the
 * chosen one checked, and a fallback's reason in one warning line under them: a touch screen has no
 * tooltip. The chosen one picked again retries a fallback that can be retried. The same live and in
 * Playback, where a quality the recording does not keep here is shown but cannot be picked
 * (`unavailable`, its reason).
 */
export function StageQualityButton({
  value,
  onChange,
  fallback,
  why,
  unavailable,
}: {
  value: StreamRole;
  onChange: (role: StreamRole) => void;
  fallback?: StageFallback;
  /** The fallback's reason as the sheet says it (`fallbackWhy`). */
  why?: string;
  unavailable?: Partial<Record<StreamRole, string>>;
}) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const name = `Picture quality, ${STREAM_SHORT[value]}`;
  const label =
    fallback === undefined
      ? name
      : t('liveBar.qualityMarked', {
          why: `${STREAM_SHORT[value]}, ${fallbackShort(fallback.reason)}`,
        });
  const close = () => {
    setOpen(false);
    button.current?.focus();
  };
  return (
    <>
      <button
        ref={button}
        type="button"
        className={styles.stageButton}
        aria-label={label}
        title={why ?? name}
        aria-haspopup="dialog"
        aria-expanded={open}
        data-slot="quality"
        data-text=""
        data-marked={fallback === undefined ? undefined : ''}
        onClick={() => {
          setOpen(true);
        }}
      >
        <span>{STREAM_SHORT[value]}</span>
        {fallback !== undefined && <StatusDot tone="warning" className={styles.stageButtonMark} />}
      </button>
      {open && (
        <BottomSheet title="Quality" onClose={close}>
          <ListMenu
            label="Picture quality"
            className={styles.sheetMenu}
            options={(['main', 'sub'] as const).map((role) => {
              const reason = unavailable?.[role];
              return {
                value: role,
                label:
                  reason === undefined
                    ? STREAM_LABEL[role]
                    : `${STREAM_LABEL[role]}, ${reason.toLowerCase()}`,
                disabled: reason !== undefined,
              };
            })}
            value={value}
            takeFocus
            onChoose={(picked) => {
              const role = picked as StreamRole;
              if (role === value) fallback?.retry?.();
              else onChange(role);
              close();
            }}
            onClose={close}
          />
          {why !== undefined && (
            <p className={styles.sheetWarning}>
              <StatusDot tone="warning" />
              <span>{why}</span>
            </p>
          )}
        </BottomSheet>
      )}
    </>
  );
}

const STREAM_LABEL: Record<StreamRole, string> = { main: 'High quality', sub: 'Low quality' };

/**
 * The reason of a fallback as "⋯" says it after its name: the first sentence, in lower case,
 * without its stop ("main stream couldn't start").
 */
export function fallbackShort(reason: string): string {
  const first = reason.split('. ')[0]?.replace(/\.$/, '') ?? reason;
  return first.charAt(0).toLowerCase() + first.slice(1);
}

const STREAM_SHORT: Record<StreamRole, string> = { sub: 'LQ', main: 'HQ' };
const STREAM_WORDS: Record<StreamRole, string> = {
  sub: 'Low quality (sub stream)',
  main: 'High quality (main stream)',
};

/** The pause of the one-camera view, kept by the view so that the time scroller says it too. */
export interface StagePause {
  /** When the picture was paused, or null while it plays. */
  at: number | null;
  onChange: (at: number | null) => void;
}

/** The PTZ button of the bar, offered only for a camera that moves and a user who may move it. */
export interface StagePtz {
  /** The pad, the lens buttons and the presets are on the picture. */
  shown: boolean;
  onChange: (shown: boolean) => void;
  /** The camera has a lens to zoom: the magnifier is then called the digital zoom. */
  lens: boolean;
  /** The PTZ control, for Click to move and Presets, which stand in the bar before the pause button while the controls are shown. */
  control?: PtzControl;
  /**
   * A state of the camera the PTZ button carries as a dot in its corner in the phone's row (zones paused while its position
   * is unknown), its words in the button's tooltip and description; its name stays "PTZ". One status at a time.
   */
  status?: StageButtonStatus;
}

/** A dot a bar button carries in its corner: its tone, and what it says in words. */
export interface StageButtonStatus {
  tone: StatusTone;
  label: string;
}

export interface StageControlsProps {
  name: string;
  figure: RefObject<HTMLElement | null>;
  /** The figure's full screen, kept by the tile across the live and Playback bars. */
  fullscreen?: FullscreenControl;
  /** The canvas a pause draws the held frame on: in the picture box, so it zooms with the videos. */
  hold: RefObject<HTMLCanvasElement | null>;
  /** The picture's zoom. */
  zoom: ZoomStore;
  /** The video in front: the one whose picture a pause holds. */
  frontVideo: () => HTMLVideoElement | null;
  /** True while there is a picture on screen to pause (the tile plays). */
  picture: boolean;
  pause?: StagePause;
  /** The manual LQ/HQ choice, for a camera with both streams. */
  quality?: StageQuality;
  /** The PTZ toggle; without it the bar has no PTZ button. */
  ptz?: StagePtz;
  /**
   * The camera is stuck away, its zones paused: said beside the time on a wide bar (`ZonesStatus`), by PTZ's dot on a phone
   * held upright (or More's, with no PTZ button, its sheet saying it). Never over the picture.
   */
  zones?: StuckAway;
  /** Says a change in the grid's polite region. */
  announce?: (text: string) => void;
  /**
   * A step back from live plays the recording that far back (the scroller's own pick): the phone's
   * row and the wide bar's step button, and the left arrow. Without it the step is not offered.
   */
  seekBack?: (stepMs: number) => void;
  /**
   * The tile's speaker (`SpeakerButton size="bar"`), the bar's mute: after play/pause on a
   * wide bar, before full screen in the phone's one row. None for a camera without sound.
   */
  speaker?: ReactNode;
  /**
   * "Hold to talk" (`TalkButton`), live only: right after the speaker on a wide bar,
   * before it in the phone's one row. None for a camera that takes no voice or a user without talk.
   */
  talk?: ReactNode;
  /**
   * "Talk settings" (`TalkSettingsButton`), with `talk`: right after it on a wide bar, after LQ/HQ in
   * the scrolling row of a phone held upright.
   */
  talkSettings?: ReactNode;
  /**
   * "Camera settings" (admins, `CameraSettingsButton`): at the right end of a wide bar, next to full
   * screen; near the end of the scrolling row on a phone held upright.
   */
  settings?: ReactNode;
}

/** A picture decoded already (a keyframe of trick play), with its size. */
export interface HeldFrame {
  image: CanvasImageSource;
  width: number;
  height: number;
}

/**
 * Holds the picture on screen: a copy of the frame in front, drawn over both videos. The
 * stream goes on underneath, so the hand-over between the two videos (livePlayer.ts) is not
 * disturbed, and taking the copy away is live again at once. False where no frame can be
 * copied, and then nothing is paused. With `toDisplaySize` the copy is no bigger than the canvas is
 * shown (its box in device pixels): a 4K frame held for a moment on a small tile is not 33 MB.
 * An image (the keyframe shown at 32× and above) is copied the same way once it is loaded, and so
 * is a keyframe this browser decoded (`HeldFrame`: its picture and size).
 */
export function holdFrame(
  video: HTMLVideoElement | HTMLImageElement | HeldFrame | null,
  canvas: HTMLCanvasElement | null,
  toDisplaySize = false,
): boolean {
  if (!video || !canvas) return false;
  const element = video instanceof HTMLVideoElement || video instanceof HTMLImageElement;
  const image = video instanceof HTMLImageElement;
  // HAVE_CURRENT_DATA: a decoded frame is there to copy.
  if (image ? !video.complete : video instanceof HTMLVideoElement && video.readyState < 2) {
    return false;
  }
  const width = element ? (image ? video.naturalWidth : video.videoWidth) : video.width;
  const height = element ? (image ? video.naturalHeight : video.videoHeight) : video.height;
  if (width === 0 || height === 0) return false;
  let context: CanvasRenderingContext2D | null = null;
  try {
    context = canvas.getContext('2d');
  } catch {
    return false;
  }
  if (!context) return false;
  let scale = 1;
  if (toDisplaySize && canvas.clientWidth > 0 && canvas.clientHeight > 0) {
    const ratio = window.devicePixelRatio || 1;
    scale = Math.min(
      1,
      (canvas.clientWidth * ratio) / width,
      (canvas.clientHeight * ratio) / height,
    );
  }
  canvas.width = Math.max(1, Math.round(width * scale));
  canvas.height = Math.max(1, Math.round(height * scale));
  try {
    context.drawImage(element ? video : video.image, 0, 0, canvas.width, canvas.height);
  } catch {
    return false;
  }
  return true;
}

/**
 * The one-camera view's bottom control bar: the time in its own capsule, play/pause, a step back
 * into Playback (its menu of steps, as Playback's), LQ/HQ
 * and full screen. Pause is offered only while there is a picture to hold, as on the timeline;
 * full screen only where the browser can do it. The speaker (`speaker`) is the bar's mute, for a
 * camera with sound.
 */
export function StageControls({
  name,
  figure,
  fullscreen: fullscreenControl,
  hold,
  zoom,
  frontVideo,
  picture,
  pause,
  quality,
  ptz,
  zones,
  announce,
  seekBack,
  speaker,
  talk,
  talkSettings,
  settings,
}: StageControlsProps) {
  const { t } = useTranslation('core');
  // A fallback said on LQ/HQ is said on "⋯" too where a tray hides the switch, and in the switch's
  // own name in one camera's phone row.
  const overflowMark = quality?.fallback ? fallbackShort(quality.fallback.reason) : undefined;
  const clock = useZoneClock();
  const now = useNow();
  // The tile's full screen when it gives one: a bar that goes (live to Playback) does not end it.
  const own = useFullscreen(fullscreenControl ? NO_FIGURE : figure);
  const { supported: fullscreen, full, toggle: toggleFull } = fullscreenControl ?? own;

  const pausedAt = pause?.at ?? null;
  const paused = pausedAt !== null;
  const togglePause = () => {
    if (!pause) return;
    if (paused) {
      pause.onChange(null);
      announce?.(`${name}: live.`);
      return;
    }
    // Only a frame that was really copied is a pause; otherwise the picture would go on under
    // the word "Paused".
    if (!holdFrame(frontVideo(), hold.current)) return;
    pause.onChange(Date.now());
    announce?.(`${name}: paused.`);
  };

  // The step back is Playback's own step (its memory too); a frame is no step from live, so 10 s.
  const [backStep, setBackStep] = useState<StepId>(() => liveStep(readStep()));
  const stepWords = stepOf(backStep);
  const stepMs = stepWords.ms ?? 0;

  // Space pauses and resumes; L resumes, as the LIVE pill of the scroller does; the left arrow
  // steps back into Playback (Shift: a minute).
  useStageKeys('live', (action) => {
    if (action.type === 'step' || action.type === 'stepMinute') {
      if (!seekBack || action.direction !== 'back') return false;
      seekBack(action.type === 'step' ? stepMs : MINUTE);
      return true;
    }
    if (!pause || !(picture || paused)) return false;
    if (action.type === 'togglePause') {
      togglePause();
      return true;
    }
    if (action.type === 'live' && paused) {
      togglePause();
      return true;
    }
    return false;
  });

  // The browser's time, not the frame's: frames carry no wall-clock time yet, so the capsule is
  // ahead of the picture by the live latency (a fraction of a second on a LAN).
  const time = pausedAt ?? now;

  // A phone held upright: one fixed row of five (StageRow).
  const compact = useMediaQuery(PHONE_UPRIGHT_QUERY);
  // Click to move and Presets: in the row on a wide bar, over the picture above the row on a phone
  // held upright.
  // Only where the bar holds a control: a pad-only camera leaves no empty tray over the picture.
  const ptzBar = ptz?.shown === true && ptz.control && ptzBarHasControls(ptz.control) && (
    <PtzBarControls control={ptz.control} />
  );
  // The dot is the phone row's: a wide bar says the state in words beside the time, never twice.
  const ptzStatus = compact ? ptz?.status : undefined;
  const ptzStatusId = useId();
  const ptzToggle = ptz && (
    <button
      type="button"
      className={styles.stageButton}
      aria-label="PTZ"
      aria-describedby={ptzStatus === undefined ? undefined : ptzStatusId}
      title={`${ptzStatus === undefined ? '' : `${ptzStatus.label}. `}${
        ptz.shown
          ? `Hide the PTZ controls. ${CENTRE_HINT}`
          : `Show the PTZ controls: a pad, optical zoom and presets. ${CENTRE_HINT}`
      }`}
      aria-pressed={ptz.shown}
      data-zoomed={ptz.shown ? '' : undefined}
      data-marked={ptzStatus === undefined ? undefined : ''}
      data-slot="ptz"
      onClick={() => {
        ptz.onChange(!ptz.shown);
        announce?.(`${name}: PTZ controls ${ptz.shown ? 'hidden' : 'shown'}.`);
      }}
    >
      <Icon icon={Joystick} />
      {ptzStatus !== undefined && (
        <>
          <StatusDot tone={ptzStatus.tone} className={styles.stageButtonMark} />
          <span id={ptzStatusId} hidden>
            {ptzStatus.label}
          </span>
        </>
      )}
    </button>
  );
  // With no PTZ button (PTZ switched off away from home), More carries the zones' dot and its sheet says them.
  const zonesInMore = zones !== undefined && ptzToggle === undefined ? zones : undefined;

  if (compact) {
    // A phone held upright: one fixed row of five under the picture, with no name row (StageRow):
    // the speaker, Hold to talk, PTZ, LQ/HQ (its sheet) and "⋯" (its sheet: talk settings, full
    // screen, the event filter, camera settings, Debug and Help, their own buttons kept mounted).
    // Back a step into Playback and play/pause stand in a capsule on the scroller's playhead line
    // (PlayheadControls; first in the row where there is no scroller); live has no step forward
    // (nothing is later) and no speed (it plays at 1×). The zoom button is not shown (a pinch zooms)
    // but stays mounted, so that the level is still said. The PTZ bar stands over the picture.
    return (
      <StageRow
        name={name}
        over={
          ptzBar && (
            <span className={styles.stageTray} data-over="">
              {ptzBar}
            </span>
          )
        }
        speaker={speaker}
        talk={talk}
        ptz={ptzToggle}
        moreMark={zonesInMore === undefined ? undefined : t('liveFollow.zonesPaused').toLowerCase()}
        quality={
          quality && (
            <StageQualityButton
              value={quality.value}
              onChange={quality.onChange}
              fallback={quality.fallback}
              why={fallbackWhy(quality)}
            />
          )
        }
        more={[
          ...(zonesInMore === undefined
            ? []
            : [
                {
                  id: 'zones',
                  label: zonesPausedText(
                    zonesInMore.resumeAt === null ? null : zonesInMore.resumeAt - now,
                    t,
                  ),
                  disabled: true,
                },
                {
                  id: 'resumeZones',
                  label: t('liveFollow.resumeZones'),
                  run: zonesInMore.busy ? undefined : zonesInMore.onHome,
                  disabled: zonesInMore.busy,
                },
              ]),
          { id: 'talkSettings', label: 'Talk settings', held: talkSettings },
          ...(fullscreen
            ? [{ id: 'full', label: full ? 'Leave full screen' : 'Full screen', run: toggleFull }]
            : []),
          { id: EVENTS_ROW, label: 'Events on the timeline' },
          { id: 'settings', label: 'Camera settings', held: settings },
          { id: 'debug', label: 'Debug', held: <StatsButton mode="live" /> },
          { id: 'help', label: 'Help', held: <ShortcutsHelp mode="live" /> },
        ]}
      >
        <span hidden>
          <ZoomControl name={name} store={zoom} announce={announce} digital={ptz?.lens === true} />
        </span>
        <span className={`${styles.stageTime} sr-only`}>
          <time dateTime={new Date(time).toISOString()}>{clock.clock(time)}</time>
          {paused && <span>Paused</span>}
        </span>
        {/* On the scroller's playhead line when it stands there, else first in the row. */}
        <PlayheadControls full={full}>
          <button
            type="button"
            className={styles.stageStep}
            aria-label={`Back ${stepWords.spoken}`}
            title={`Back ${stepWords.label}`}
            disabled={!seekBack}
            onClick={() => {
              seekBack?.(stepMs);
            }}
          >
            −{stepWords.short}
          </button>
          {pause && (picture || paused) ? (
            <button
              type="button"
              className={styles.stageButton}
              aria-label={paused ? 'Play' : 'Pause'}
              title={paused ? 'Play (Space)' : 'Pause (Space)'}
              onClick={togglePause}
            >
              <Icon icon={paused ? Play : Pause} />
            </button>
          ) : (
            // The row never has a hole: Play stands there, disabled, until there is a picture.
            <button
              type="button"
              className={styles.stageButton}
              aria-label="Play"
              title="Nothing to play here"
              disabled
            >
              <Icon icon={Play} />
            </button>
          )}
        </PlayheadControls>
      </StageRow>
    );
  }

  return (
    <>
      <div
        className={styles.stageBar}
        role="toolbar"
        aria-label={`Controls of ${name}`}
        data-overlay=""
      >
        <span className={styles.stageTime}>
          <time dateTime={new Date(time).toISOString()}>{clock.clock(time)}</time>
          {/* The Play icon shows the state and the capsule keeps its width (the bar has one row on a phone): the word is for a screen reader. */}
          {paused && <span className="sr-only">Paused</span>}
        </span>
        {zones !== undefined && <ZonesStatus away={zones} />}
        {ptzBar}
        {pause && (picture || paused) && (
          <button
            type="button"
            className={styles.stageButton}
            aria-label={paused ? 'Play' : 'Pause'}
            title={paused ? 'Play (Space)' : 'Pause (Space)'}
            onClick={togglePause}
          >
            <Icon icon={paused ? Play : Pause} />
          </button>
        )}
        {seekBack && (
          <LiveStepButton
            step={backStep}
            onStep={(ms) => {
              seekBack(ms);
            }}
            onChoose={setBackStep}
            announce={announce}
          />
        )}
        {speaker}
        {talk}
        {talkSettings}
        <StageOverflow mark={overflowMark}>
          <StatsButton mode="live" />
          <ShortcutsHelp mode="live" />
          {ptzToggle}
          <ZoomControl name={name} store={zoom} announce={announce} digital={ptz?.lens === true} />
          {quality && <QualitySwitch quality={quality} />}
          {fullscreen && (
            <button
              type="button"
              className={styles.stageButton}
              aria-label={full ? 'Leave full screen' : 'Full screen'}
              title={full ? 'Leave full screen' : 'Full screen'}
              onClick={toggleFull}
            >
              <Icon icon={full ? Minimize : Maximize} />
            </button>
          )}
          {settings}
        </StageOverflow>
      </div>
    </>
  );
}
