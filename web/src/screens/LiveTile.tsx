import { VideoOff } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Icon } from '../components/Icon';
import {
  useCallback,
  useContext,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type ReactNode,
  type RefObject,
} from 'react';
import { DEFAULT_FIT, QUALITY_SCALE, isZoomed, type PictureFit } from '../video/zoom';
import { useApi } from '../api/context';
import type { DeviceStatus, StreamRole } from '../api/types';
import { SegmentedControl } from '../components/SegmentedControl';
import { StatusDot, type StatusTone } from '../components/StatusDot';
import { canPlay, codecName, mediaSourceClass } from '../video/codecs';
import { LiveGridContext, LiveSocketContext, PictureFrameContext } from '../video/context';
import { Lingering, OFFLINE_RETRY_MS, type ConnectionSlots, type Place } from '../video/liveGrid';
import { LivePlayer, type LiveAudio, type SwitchFailure } from '../video/livePlayer';
import { liveSoundReading, recordedSoundReading } from '../audio/audioStats';
import { liveSoundOf } from '../audio/liveSound';
import { recordedFormatFor } from '../audio/recordedFormat';
import { SpeakerButton } from '../audio/SpeakerButton';
import { TalkButton } from '../audio/talk/TalkButton';
import { TalkSettingsButton } from '../audio/talk/TalkSettingsButton';
import { usePermissions } from '../api/permissions';
import { useCameraAudio } from '../audio/useCameraAudio';
import { useTileAudio } from '../audio/useTileAudio';
import { setVolume, useVolume } from '../audio/volume';
import audioStyles from './liveTileAudio.module.css';
import { NetworkTally } from '../video/statsProbe';
import { navigate } from '../navigation';
import { liveFramesMark } from './liveEdge';
import type { LiveState } from '../video/liveStream';
import { statusDot } from './deviceLook';
import { focusIsFree } from './focusFree';
import styles from './screens.module.css';
import type { LoadedCoverage } from './nextFootage';
import { PlaybackControls } from './PlaybackControls';
import type { Neighbours } from './stepping';
import { useTime, type PlaybackView } from './playback';
import { useGridTile, type GridTilePlayback } from './gridTile';
import { scrubStillShown } from './live/gridScrub';
import { HeldPicture } from './HeldPicture';
import type { PictureSource } from './pictureLayer';
import { holdFrame, StageControls, type StagePause, type StageQuality } from './StageControls';
import { StatsOverlay } from './StatsOverlay';
import { useStatsOpen } from './statsLogic';
import type { KeepRanking, Membership } from '../video/keepRanking';
import { useKeepSubOpen } from './keepSubOpen';
import { useFullscreen } from './useFullscreen';
import { usePictureHold } from './usePictureHold';
import { useZoneClock } from './useZoneClock';
import { pictureLabel, useStageZoom, useZoomedIn } from './useStageZoom';
import { FILL_WORDS } from './holeFill';
import { ZoomBadge, ZoomMinimap } from './ZoomControl';
import { liveHref } from './liveAddress';
import { PtzCalibrationMark, PtzCalibrationPanel } from './ptz/PtzCalibrationPanel';
import { FollowBadge, FollowBracket } from './ptz/FollowLayer';
import { zonesPausedText } from './ptz/FollowStatus';
import { useCameraFollowRule } from './ptz/FollowStatus';
import { PtzLayer } from './ptz/PtzLayer';
import { ZoneStageHost, type ZoneStage } from './zones/zoneStage';
import { ReplayStageHost } from './replay/ReplayStage';
import { useFollow } from './ptz/useFollow';
import { usePtz, usePtzOffered, writeShown } from './ptz/usePtz';
import { usePtzCalibration } from './ptz/usePtzCalibration';
import { DEFAULT_LABELS, isEngaged, labelView, useEngagement, type LabelMode } from './tileLabels';
import type { RangeSession } from './timeline/useRangeSelect';
import { PrivacyMaskLayer } from '../video/PrivacyMaskLayer';
import { usePrivacyMasks, type PrivacyMasks } from '../video/privacyMasks';

/**
 * A pointer resting on a tile, or the keyboard's focus staying on it, this long starts opening
 * its main stream out of sight. Not at once: moving the pointer across a wall, or tabbing
 * through it, must not open a main stream per tile it passes.
 */
export const HOVER_PREPARE_MS = 300;
/**
 * For this long after the one-camera view opens, the tile does not say its own state: the view
 * says it has opened, and a second line at once would cut that one off for a screen reader.
 */
export const STAGE_QUIET_MS = 1000;

export interface LiveTileProps {
  deviceId: string;
  /**
   * The grid's scrub preview: the camera's picture at the moment the grid's handle is dragged to
   * (a still's object URL, or a keyframe decoded here), over the tile's own picture; null or absent
   * otherwise.
   */
  scrubStill?: PictureSource | null;
  /**
   * The moment the grid's handle was let go at, while the scrub stills wait for the tiles: this
   * tile drops its still once its own picture is at that moment. Null during a drag.
   */
  scrubReleasedAt?: number | null;
  name: string;
  stream: StreamRole;
  /** Another socket address than the device's live stream: an adoption's preview. */
  url?: string;
  /** The stream's codec where the device list knows it: one this device cannot play opens no socket. */
  codec?: string | null;
  /** Each stream's codec where the device list knows it, for a switch to the other stream. */
  codecs?: Partial<Record<StreamRole, string | null>>;
  /**
   * True for a camera the box has as offline. The tile connects all the same, because the
   * socket knows first when the camera is back, but asks only every OFFLINE_RETRY_MS; until
   * a picture comes it says "Offline".
   */
  offline?: boolean;
  /** The device's status where the list knows it: tells "Needs attention" from "Unreachable" for an `offline` tile. */
  deviceStatus?: DeviceStatus;
  /**
   * The stream's frames per second where the device list knows them, so that a slow camera
   * is not called stalled between two of its frames.
   */
  frameRate?: number | null;
  /** The tile's place in the grid. When there are more tiles than places, the first ones play. */
  order?: number;
  /**
   * False when opening the one-camera view would not play the main stream (the live quality
   * setting is low): hovering or pressing the tile then prepares nothing.
   */
  prepareMain?: boolean;
  /** True while the screen waits for the live settings: the tile connects when this ends, saying "Connecting…" meanwhile. */
  hold?: boolean;
  /** The streams the camera has. With two, and `onStreamChange`, the tile has a switch. */
  streams?: readonly StreamRole[];
  onStreamChange?: (stream: StreamRole) => void;
  /** Where the camera's name leads: its camera view with the timeline. */
  href?: string;
  /** The tooltip of that link; "Recordings of …" unless given. */
  linkTitle?: string;
  /** A plain click on that link, instead of following it (the grid in Playback opens the camera at its clock). */
  onLinkClick?: () => void;
  /** Another view plays this camera (the side panel): the tile lets go of its stream and its place, and says so. */
  held?: boolean;
  /** False where a title above already names the camera: the name is then read out only. */
  showName?: boolean;
  /**
   * Opens the one-camera view. The tile then has a button over its picture; pressing it,
   * focusing it or resting a pointer on it starts opening the main stream out of sight.
   */
  onOpen?: () => void;
  /** The tile is the one-camera view: large, with a heading, a control bar and a way back. */
  stage?: TileStage;
  /**
   * The grid in Playback: while it is `active`, the tile plays its camera's recording on
   * the grid's shared clock instead of the live picture. Given in Live too, so that going back
   * to live is a change of this one prop.
   */
  gridPlayback?: GridTilePlayback;
  /** Another camera is shown large over the grid: this tile lets its stream go after a while. */
  suspended?: boolean;
  /**
   * The tab index of the button over the picture: -1 in a list that is one stop for the
   * keyboard, whose arrow keys move between its items (the one-camera view's thumbnails).
   */
  openTabIndex?: number;
  /** When the tile shows its name and state (`liveview.labels`); on hover where not given. */
  labels?: LabelMode;
  /** True: nobody is pointing at anything (a full-screen wall left alone): a hover shows nothing. */
  quiet?: boolean;
  /** False: the picture keeps its brightness when it is not live (`liveview.dim_when_catching_up`); false where not given. */
  dim?: boolean;
  /** How the picture fills the tile (`liveview.fit`), every layer the same; stretch where not given. */
  fit?: PictureFit;
  /**
   * The tile of the grid takes the digital zoom: Ctrl+wheel and pinch to zoom, a drag
   * to pan, the keys on the button over the picture. The one-camera view always does; this is
   * for the grid, and is false for the thumbnails beside the large view.
   */
  zoomable?: boolean;
  /**
   * The camera's privacy masks, blacked out over every picture of the tile; the
   * device's `privacyMasks` where the screen has it, `[]` for a picture that has none (an adoption's
   * preview). Left out, the tile reads them, its picture covered until they are known.
   */
  privacyMasks?: PrivacyMasks | null;
  /**
   * Given while a tile of the grid on its sub stream may go to main for a zoom (live quality
   * auto, the camera has both streams): called once when the zoom passes 1.5×, if the grid has a
   * place to spare for the heavier stream. Without one, the tile stays on sub and says "LQ".
   */
  zoomUpgrade?: () => void;
  /** The tile gave back the place it held for main (its stream went back to sub): main is no longer owed it. */
  zoomRelease?: () => void;
  /**
   * The tile has a speaker (the Live grid and the one-camera view): in its corner, or in the bar
   * when it is the one-camera view. Thumbnails beside the large view, the grid in Playback
   * and previews have none. A camera with no audio input has none either.
   */
  sound?: boolean;
}

/** How long an upgrade to main has to show before a place held for it is given back. */
const UPGRADE_CHECK_MS = 2000;

/** Unmutes a picture's element at `volume` while its sound is to be heard, else mutes it. */
function hear(video: HTMLVideoElement | null, heard: boolean, volume: number): void {
  if (!video) return;
  video.muted = !heard;
  video.volume = volume;
}

/** The one-camera view's playback, always present on the tile shown large. */
export interface StagePlayback {
  /** True in Playback: the address has a moment, and the recording is what is on screen. */
  active: boolean;
  /** The moment the address asks for: where the clock stands until the picture has a time. */
  at: number | null;
  view: PlaybackView;
  /** The coverage on the time scroller, for the choice of quality here. */
  coverage: LoadedCoverage | null;
  /** The viewer chose LQ or HQ for the recording. */
  onQuality: (role: StreamRole) => void;
  /** The recordings before and after the moment, for the N and P keys. */
  neighbours: Neighbours | null;
  /** Back to live, for the L key. */
  onLive: () => void;
  /** The clip range of the time scale, for the Clip button, "Add to case" and the commit bar. */
  range?: RangeSession;
}

export interface TileStage {
  /**
   * False when the view came from a thumbnail beside it: the focus stays in the thumbnail
   * list, and the heading does not take it.
   */
  focusHeading?: boolean;
  /** The manual LQ/HQ choice of the control bar. */
  quality?: StageQuality;
  /** The pause of the control bar, which the view shares with its time scroller. */
  pause?: StagePause;
  /** The recording's video element, drawn by the tile; kept apart from `playback`, which is read in render. */
  recordedRef?: RefObject<HTMLVideoElement | null>;
  /** Playback: a recording instead of the live picture, with a control bar of its own. */
  playback?: StagePlayback;
  /**
   * The picture was zoomed in past where `auto` quality wants the main stream (Live only; asked
   * again only when the zoom crosses that level anew, so a later LQ stays).
   */
  onZoomedIn?: () => void;
  /** The address asks for the camera's click-to-move calibration (`?calibrate=ptz`, from its PTZ settings). */
  calibrate?: boolean;
  /** "Camera settings" at the end of the live bar (admins only). */
  settings?: ReactNode;
  /** The camera's panel is open beside the view: in full screen the picture keeps clear of it. */
  panelOpen?: boolean;
  /** The zone editor's second host: while its Zones tab is open, the zones are drawn on this picture. */
  zones?: ZoneStage;
  /** An analysis replay's overlay (`ReplayPicture`), laid over the picture's drawn frame while its panel is open. */
  replay?: ReactNode;
  /** The phone's swipe between cameras and its dots (`CameraSwipe` in Live), at the picture's foot. */
  swipe?: ReactNode;
}

/** What a tile can be doing: the stream's states, or not playing because of where the tile is. */
export type TileState = LiveState | 'paused' | 'limit' | 'held' | 'noRecording';

interface Words {
  /** The state in a word or three, always shown beside the camera's name. */
  label: string;
  /** What the user needs to know beyond that, in the middle of the tile. */
  explanation?: string;
  tone: StatusTone;
}

const STREAM_LABEL: Record<StreamRole, string> = { sub: 'Sub', main: 'Main' };
const STREAM_NAME: Record<StreamRole, string> = { sub: 'Sub stream', main: 'Main stream' };

/** The states that end a stream for good: nothing plays until the tile is given another stream. */
function isFinal(state: LiveState): boolean {
  return state === 'unsupported' || state === 'signedOut';
}

/** What the tile says of a recording: the time is always in the label, never the word "Live". */
function describePlayback(
  state: PlaybackView['state'],
  detail: string | undefined,
  timeLabel: string | null,
  previewing: PlaybackView['previewing'] = null,
): Words {
  // While the handle is dragged the picture is a preview of the moment, not the recording playing.
  const word = previewing === null ? 'Playback' : 'Preview';
  const label = timeLabel === null ? word : `${word}, ${timeLabel}`;
  switch (state) {
    case 'nothing':
      return { label, explanation: 'There is no footage after that moment.', tone: 'warning' };
    case 'unsupported':
      return {
        label,
        explanation: detail?.includes('.')
          ? `This device cannot play this camera's video (${codecName(detail)}).`
          : 'This browser cannot play video here.',
        tone: 'danger',
      };
    case 'failed':
      return {
        label,
        explanation: detail ?? 'The recording could not be played.',
        tone: 'danger',
      };
    case 'loading':
      return { label, tone: 'warning' };
    default:
      return { label, tone: 'neutral' };
  }
}

/** What a tile of the grid in Playback says: the time of the clock, or why there is no picture. */
function describeGridPlayback(
  state: TileState,
  view: PlaybackView,
  timeLabel: string | null,
  places: number,
): Words {
  switch (state) {
    case 'noRecording':
      return { label: 'No recording', tone: 'neutral' };
    case 'limit':
      return {
        label: 'Not playing',
        explanation: `Paused to save bandwidth: ${String(places)} cameras play at once on this page. This one plays when another leaves the screen.`,
        tone: 'warning',
      };
    case 'paused':
      return {
        label: timeLabel === null ? 'Playback' : `Playback, ${timeLabel}`,
        tone: 'neutral',
      };
    default:
      return describePlayback(view.state, view.detail, timeLabel);
  }
}

/** How long the last recorded picture stays up while live catches up, at most. */
const LEAVING_MS = 10_000;
/** The recording's states in which a picture is on screen. */
const PICTURE_STATES = new Set<PlaybackView['state']>(['playing', 'paused', 'caughtUp', 'ended']);

function describe(
  state: TileState,
  detail: string | undefined,
  places: number,
  offline: boolean,
  status?: DeviceStatus,
): Words {
  if (offline && (state === 'connecting' || state === 'waiting' || state === 'reconnecting')) {
    // The colour is the device list's own (deviceLook): red only for what a user has to fix.
    return status === 'needs-attention'
      ? { label: 'Needs attention', tone: statusDot(status) }
      : { label: 'Unreachable', tone: 'neutral' };
  }
  switch (state) {
    case 'playing':
      return { label: 'Live', tone: 'success' };
    case 'catchingUp':
      // The picture is coming or behind the live moment: not called live until it is.
      return { label: 'Catching up…', tone: 'warning' };
    case 'stalled':
      return { label: 'No signal', tone: 'warning' };
    case 'reconnecting':
      return { label: 'Reconnecting…', tone: 'warning' };
    case 'waiting':
      return { label: 'Waiting for camera', tone: 'warning' };
    case 'failed':
      return {
        label: 'Cannot play',
        explanation: 'The browser could not play this video. Trying again.',
        tone: 'danger',
      };
    case 'unsupported':
      return {
        label: 'Cannot play',
        explanation:
          detail === undefined
            ? 'This browser cannot play live video.'
            : `This device cannot play this camera's video (${codecName(detail)}).`,
        tone: 'danger',
      };
    case 'signedOut':
      return {
        label: 'Signed out',
        explanation: 'Sign in again to see this camera.',
        tone: 'danger',
      };
    case 'paused':
      return { label: 'Paused', tone: 'warning' };
    case 'limit':
      return {
        label: 'Not playing',
        explanation: `${places} cameras play at once on this page. This one starts when another leaves the screen.`,
        tone: 'warning',
      };
    case 'held':
      return { label: 'Shown in the panel', tone: 'neutral' };
    case 'noRecording':
      return { label: 'No recording', tone: 'neutral' };
    case 'connecting':
      return { label: 'Connecting…', tone: 'warning' };
  }
}

/**
 * Why the picture stays on the stream it is on, in plain words: the tooltip and description of
 * the quality switch, the grid tile's badge, and what the polite region says
 * (never a sentence under the name).
 */
export function switchNote(
  wanted: StreamRole,
  showing: StreamRole,
  reason: SwitchFailure,
  detail?: string,
): string {
  const what = STREAM_NAME[wanted];
  const it = what.toLowerCase();
  const because = {
    unsupported:
      detail === undefined
        ? `This device can't play the ${it}.`
        : `This device can't play the ${it} (${codecName(detail)}).`,
    unavailable: `The camera isn't sending the ${it} now.`,
    unreachable: `${what} couldn't be reached.`,
    failed: `The browser couldn't play the ${it}.`,
    timeout: `${what} couldn't start.`,
    slow: `${what} is slow to start.`,
  }[reason];
  return `${because} Showing the ${STREAM_NAME[showing].toLowerCase()}.`;
}

/** A switch that gave up: asked again on the user's word. Not one the device cannot play, nor one still under way. */
export function canRetry(reason: SwitchFailure): boolean {
  return reason !== 'unsupported' && reason !== 'slow';
}

/**
 * The sound's hand-over the tile tracks after `setAudio` (`began`: it began one for `wanted`, the
 * new sound's address or 'off'). Only a hand-over begun for the sound is the sound's: during a
 * sub→main lead-in none is, and a failed switch to main then is the picture's, said as one. The
 * same sound again (a new object) begins none and leaves the one under way for it tracked.
 */
export function soundSwitchAfter(
  began: boolean,
  tracked: string | null,
  wanted: string,
): string | null {
  if (began) return wanted;
  return tracked === wanted ? tracked : null;
}

/**
 * Whether the element is on screen in a tab that is showing: null until that is known, then
 * true after a short wait on screen and false after a longer one off it (see `Lingering`).
 * A suspended tile counts as off screen.
 *
 * `keep` (the View option "Keep sub streams of all cameras open") adds `holding`: true at once,
 * on screen or not, while the tab shows and the tile is not suspended. It says nothing about
 * what is in view; the tile uses it to stay connected on its sub stream. `viewing` is whether the
 * tile is in view now, with no delay: a tile coming into view outranks the kept ones at once.
 */
function useOnScreen(
  element: RefObject<Element | null>,
  suspended: boolean,
  keep: boolean,
): { onScreen: boolean | null; holding: boolean; viewing: boolean } {
  const [onScreen, setOnScreen] = useState<boolean | null>(null);
  const [holding, setHolding] = useState(false);
  const [viewing, setViewing] = useState(false);
  const update = useRef<() => void>(() => undefined);
  const isSuspended = useRef(suspended);
  const isKeeping = useRef(keep);

  useEffect(() => {
    const node = element.current;
    if (!node) return;
    const lingering = new Lingering(setOnScreen);
    // Where the browser cannot say what is in view, everything counts as in view.
    let inView = typeof IntersectionObserver === 'undefined';
    // The observer reports once as it starts; until it has, nothing is known of where the tile is.
    let reported = typeof IntersectionObserver === 'undefined';
    const check = () => {
      const shows = document.visibilityState !== 'hidden' && !isSuspended.current;
      const wanted = inView && shows;
      setHolding(isKeeping.current && shows);
      setViewing(wanted);
      lingering.set(wanted);
      // A tile that starts out of view is paused at once; there is nothing to linger for.
      if (!wanted && reported) setOnScreen((known) => known ?? false);
    };
    update.current = check;
    const observer =
      typeof IntersectionObserver === 'undefined'
        ? null
        : new IntersectionObserver((entries) => {
            reported = true;
            inView = entries.at(-1)?.isIntersecting ?? false;
            check();
          });
    observer?.observe(node);
    if (!observer) check();
    document.addEventListener('visibilitychange', check);
    return () => {
      observer?.disconnect();
      document.removeEventListener('visibilitychange', check);
      lingering.dispose();
      update.current = () => undefined;
    };
  }, [element]);

  useEffect(() => {
    isSuspended.current = suspended;
    isKeeping.current = keep;
    update.current();
  }, [suspended, keep]);

  return { onScreen, holding, viewing };
}

/**
 * A place among the grid's simultaneous streams: null until asked, then whether the tile has one.
 * With a `ranking` (the grid keeps sub streams open), the place is held in the rank the ranking
 * gives: a tile out of view (`seen` false) after every tile in view, nearest first.
 */
function usePlace(
  wanted: boolean,
  slots: ConnectionSlots | undefined,
  order: number,
  ranking?: KeepRanking,
  seen = true,
): boolean | null {
  const [granted, setGranted] = useState<boolean | null>(null);
  // The order as it is when the tile asks. A camera added before this one later on does not
  // make a playing tile ask again.
  const asked = useRef(order);
  useEffect(() => {
    asked.current = order;
  }, [order]);

  const held = useRef<Place | null>(null);
  useEffect(() => {
    if (!wanted || !slots) return;
    const place = slots.request(setGranted, asked.current);
    held.current = place;
    return () => {
      held.current = null;
      place();
      setGranted(null);
    };
  }, [wanted, slots]);

  const member = useRef<Membership | null>(null);
  const isSeen = useRef(seen);
  useEffect(() => {
    if (!ranking || !wanted || !slots) return;
    member.current = ranking.join(asked.current, isSeen.current, (rank) => {
      held.current?.reorder(rank);
    });
    ranking.recompute();
    return () => {
      member.current?.leave();
      member.current = null;
    };
  }, [ranking, wanted, slots]);
  useEffect(() => {
    isSeen.current = seen;
    member.current?.seen(seen);
  }, [seen]);

  if (!slots) return wanted;
  return wanted ? granted : null;
}

interface Shown {
  state: LiveState;
  detail?: string;
}

interface Note {
  /** The address the switch was to. */
  url: string;
  reason: SwitchFailure;
  detail?: string;
}

/**
 * One live picture: a stream over a WebSocket, played through Media Source Extensions. All of
 * that is `LivePlayer`; the tile decides when it runs (on screen, and within the grid's limit)
 * and says in words what it is doing. A change of stream is a hand-over inside the same
 * player and the same two video elements, so the picture never goes blank.
 */
export function LiveTile({
  deviceId,
  scrubStill = null,
  scrubReleasedAt = null,
  name,
  stream,
  url,
  codec = null,
  codecs,
  offline = false,
  deviceStatus,
  frameRate = null,
  order = 0,
  prepareMain = true,
  hold = false,
  streams,
  onStreamChange,
  href,
  linkTitle,
  onLinkClick,
  held = false,
  showName = true,
  onOpen,
  stage,
  gridPlayback,
  suspended = false,
  openTabIndex,
  labels = DEFAULT_LABELS,
  quiet = false,
  dim = false,
  fit = DEFAULT_FIT,
  zoomable = false,
  privacyMasks,
  zoomUpgrade,
  zoomRelease,
  sound = false,
}: LiveTileProps) {
  const api = useApi();
  const createSocket = useContext(LiveSocketContext);
  const grid = useContext(LiveGridContext);
  const figure = useRef<HTMLElement>(null);
  const { engagement, handlers: engage } = useEngagement();
  const first = useRef<HTMLVideoElement>(null);
  const second = useRef<HTMLVideoElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  /** Until when the tile does not announce its state (STAGE_QUIET_MS). */
  const quietUntil = useRef(0);
  const playerRef = useRef<LivePlayer | null>(null);
  // What the live sockets of this tile receive, for the stats overlay (a count per message).
  const tally = useMemo(() => new NetworkTally(), []);
  const [statsOn, setStatsOn] = useStatsOpen();
  const captionId = useId();
  const staged = stage !== undefined;
  const playback = stage?.playback;
  /** The one-camera view plays a recording. */
  const stagedRecording = playback?.active === true;
  /** The grid is in Playback and this tile plays its camera's recording on the shared clock. */
  const gridRecording = gridPlayback?.active === true && !staged;
  const recording = stagedRecording || gridRecording;
  // "Keep sub streams of all cameras open": a live grid tile out of view stays on its sub stream
  // and goes back to the stream asked for, by the usual hand-over, when it is in view again.
  const hasSub = streams?.includes('sub') === true;
  const [keepSetting] = useKeepSubOpen();
  const keeping =
    keepSetting && grid !== null && !staged && !recording && url === undefined && hasSub;
  const { onScreen, holding, viewing } = useOnScreen(figure, suspended, keeping);
  // Only a tile known to be out of view: one in view starts as ever (a tile not yet known is in view).
  const wantedRole = keeping && onScreen === false ? 'sub' : stream;
  const address = url ?? api.liveUrl(deviceId, wantedRole);
  const cellTime = useTime(stagedRecording ? playback.view.time : null);
  const gridTime = useTime(gridRecording ? gridPlayback.labelTime : null);
  const recordedTime = gridRecording
    ? gridTime
    : (cellTime ?? (stagedRecording ? playback.at : null));
  const clock = useZoneClock();
  // One full screen for the figure, whichever bar (live or Playback) is drawn: a step back from
  // live, or back to live, swaps the bar and must not end it.
  const fullscreen = useFullscreen(figure);
  const leaving = useRef<HTMLCanvasElement>(null);
  const focusHeading = useRef(true);
  const wantsHeading = stage?.focusHeading !== false;

  const holdCanvas = useRef<HTMLCanvasElement>(null);
  const recordedVideo = stage?.recordedRef;
  const previewHold = useRef<HTMLCanvasElement>(null);
  // PTZ (Live, large picture): a double-click centres the camera there while the PTZ controls are shown.
  const centering = useRef<
    ((point: { x: number; y: number }, client?: { x: number; y: number }) => void) | null
  >(null);
  /** PTZ click to move: a single click or tap of the picture centres the camera. */
  const singleClick = useRef(false);
  // The PTZ controls only for a user who may move the camera: nothing is read or shown for anyone else.
  const { has: mayDo, isAdmin } = usePermissions();
  const mayMovePtz = mayDo('ptz');
  const ptz = usePtz(deviceId, staged && !recording && mayMovePtz);
  // In Playback PTZ is not offered, but one camera's phone row has a PTZ row in "⋯" that goes live.
  const ptzInPlayback = usePtzOffered(deviceId, staged && recording && mayMovePtz);
  const { t } = useTranslation('core');
  // Follow: the follow of the camera shown large, for a user who may move it, on a camera that may follow.
  const follow = useFollow(ptz, ptz.followable);
  // A follow's end brings the camera back: whether its position is known again comes with the capabilities.
  const followEnded = follow.ended;
  const reloadPtz = ptz.reload;
  useEffect(() => {
    if (followEnded !== null) reloadPtz();
  }, [followEnded, reloadPtz]);
  // The camera's Follow automatically, for the auto-follow status beside the badge: an admin's read.
  const autoFollow = useCameraFollowRule(deviceId, ptz.followable && isAdmin);
  // The camera's zone editor, open in its panel: its canvas is drawn over this big picture.
  const zoneStage = stage?.zones;
  const zonesHere = staged && zoneStage?.editing === true;
  /** The video in front (of the two a hand-over plays), read again each time: the snapshot copies it, the calibration measures on it. */
  const frontVideo = useCallback(
    () =>
      [first.current, second.current].find((video) => video?.hasAttribute('data-front')) ?? null,
    [],
  );
  const readPicture = useContext(PictureFrameContext);
  // The click-to-move calibration the camera's PTZ settings asked for. Once its guide is open, the address drops the ask, with no
  // new history entry but with the hashchange that Live reads its path from (as going back to live does).
  const calibration = usePtzCalibration(deviceId, staged && !recording, stage?.calibrate === true, {
    onOpened: () => {
      navigate(liveHref(deviceId), { replace: true });
    },
    onFinished: ptz.reload,
    readFrame: () => readPicture(frontVideo()),
  });
  const calibrating = calibration.active;
  // A Stop (an unmount, a blur, the tab hidden) would cut the box's lease and end the calibration: none is sent while it runs.
  // Set in render, so that it is in force before any cleanup of this render runs.
  ptz.setCalibrating(calibrating);
  useEffect(() => {
    if (calibrating) {
      // While calibrating, a click of the picture (single or double) is the calibration's only: never a move, never a zoom.
      centering.current = calibration.pick;
      singleClick.current = true;
      return;
    }
    // Follow on: a click (or a tap) of the picture follows what is there, never a move or a zoom.
    if (ptz.followMode && !ptz.blocked) {
      centering.current = follow.start;
      singleClick.current = true;
      return;
    }
    // Not while someone else has the camera: a click would only be refused again.
    centering.current = ptz.shown && ptz.offer?.center && !ptz.blocked ? ptz.centerAt : null;
    singleClick.current = ptz.clickToMove;
  });
  /** The grid tile's recorded video, known once its player is made (below). */
  const gridVideo = useRef<RefObject<HTMLVideoElement | null> | null>(null);
  const {
    store: zoomStore,
    picture: pictureRef,
    layer: layerRef,
  } = useStageZoom(
    staged || zoomable,
    centering,
    () => {
      const video = stagedRecording
        ? (recordedVideo?.current ?? null)
        : gridRecording
          ? (gridVideo.current?.current ?? null)
          : ([first.current, second.current].find((candidate) =>
              candidate?.hasAttribute('data-front'),
            ) ?? null);
      return video && video.videoWidth > 0 && video.videoHeight > 0
        ? { width: video.videoWidth, height: video.videoHeight }
        : null;
    },
    fit,
    staged ? 'stage' : 'grid',
    singleClick,
  );
  // The zoom lasts for one view only: another place (grid or large), another camera, or Live and
  // Playback start at 1x. Nothing stores it, so a refresh does too.
  useEffect(() => {
    zoomStore.reset();
  }, [zoomStore, staged, deviceId, stagedRecording, gridRecording]);
  // The calibration measures on the whole picture, and its clicks and mark are points of it: it holds the view at 1x (no wheel, pinch or keys).
  useEffect(() => {
    zoomStore.lock(calibrating);
  }, [zoomStore, calibrating]);
  const zoomedIn = useZoomedIn(zoomStore);
  const readMasks = usePrivacyMasks(privacyMasks === undefined ? deviceId : null);
  const masks = privacyMasks === undefined ? readMasks : (privacyMasks ?? []);
  const zoomed = useSyncExternalStore(zoomStore.subscribe, () => isZoomed(zoomStore.get()));
  /** The switch to main for a zoom was made (once per zoom): a later LQ is the viewer's. */
  const autoSwitched = useRef(false);
  const onZoomedIn = useRef(stage?.onZoomedIn);
  useEffect(() => {
    onZoomedIn.current = stage?.onZoomedIn;
  }, [stage?.onZoomedIn]);
  useEffect(() => {
    if (!zoomed) autoSwitched.current = false;
  }, [zoomed]);
  // A tile of the grid that is zoomed goes to main if the grid has a place to spare for it (Task
  // 76); with none, it stays on sub and says so. The place is kept as long as the tile plays main
  // (zooming back to 1× does not downgrade), and given back with the stream or the tile.
  const [lowQuality, setLowQuality] = useState(false);
  const upgrade = useRef(zoomUpgrade);
  const recordingNow = useRef(gridRecording);
  useEffect(() => {
    upgrade.current = zoomUpgrade;
    recordingNow.current = gridRecording;
  }, [zoomUpgrade, gridRecording]);
  const spare = useRef<(() => void) | null>(null);
  const check = useRef<ReturnType<typeof setTimeout> | null>(null);
  const streamNow = useRef(stream);
  const released = useRef(zoomRelease);
  useEffect(() => {
    released.current = zoomRelease;
  }, [zoomRelease]);
  /** The extra place goes back, and the screen is told so that main is not played without it. */
  const letGoSpare = () => {
    if (spare.current === null) return;
    spare.current();
    spare.current = null;
    released.current?.();
  };
  useEffect(() => {
    if (!zoomedIn || !staged || stagedRecording || autoSwitched.current) return;
    autoSwitched.current = true;
    onZoomedIn.current?.();
  }, [zoomedIn, staged, stagedRecording]);
  useEffect(() => {
    if (!zoomable || staged) return;
    let done = false;
    const watch = () => {
      const scale = zoomStore.get().scale;
      if (scale <= 1) {
        done = false;
        setLowQuality(false);
        return;
      }
      if (scale <= QUALITY_SCALE || done || recordingNow.current || !upgrade.current) return;
      done = true;
      const give = grid ? grid.slots.reserve() : () => undefined;
      if (give === null) {
        setLowQuality(true);
        return;
      }
      spare.current?.();
      spare.current = give;
      upgrade.current();
      // An upgrade that did not make the tile play main holds no place for it.
      if (check.current !== null) clearTimeout(check.current);
      check.current = setTimeout(() => {
        check.current = null;
        if (streamNow.current !== 'main') letGoSpare();
      }, UPGRADE_CHECK_MS);
    };
    return zoomStore.subscribe(watch);
  }, [zoomable, staged, zoomStore, grid]);
  useEffect(() => {
    streamNow.current = stream;
    if (stream !== 'main') letGoSpare();
  }, [stream]);
  useEffect(
    () => () => {
      if (check.current !== null) clearTimeout(check.current);
      // Also told to the screen: a tile removed on main must not come back on main without its place.
      letGoSpare();
    },
    [],
  );

  const [shown, setShown] = useState<Shown | null>(null);
  const [showing, setShowing] = useState<string | null>(null);
  const [note, setNote] = useState<Note | null>(null);
  const [front, setFront] = useState<0 | 1>(0);

  const roleOf = (at: string | null): StreamRole | null =>
    at === null || url !== undefined
      ? null
      : at === api.liveUrl(deviceId, 'main')
        ? 'main'
        : at === api.liveUrl(deviceId, 'sub')
          ? 'sub'
          : null;

  // A tile that cannot play, or whose stream ended for good, takes no place from one that can.
  // A tile that shows a picture of another stream is told by its player when this one cannot
  // play, and keeps the picture it has.
  const onOther =
    showing !== null &&
    showing !== address &&
    (shown?.state === 'playing' || shown?.state === 'catchingUp' || shown?.state === 'stalled');
  const playable = useMemo(() => {
    const Source = mediaSourceClass();
    return Source !== null && (codec === null || canPlay(codec, Source) || onOther);
  }, [codec, onOther]);
  const ended = shown !== null && isFinal(shown.state);
  // A tile that keeps its sub stream open stays connected out of view (`holding`).
  const connected = onScreen === true || (keeping && holding && onScreen === false);
  // In the one-camera view's Playback the live stream is let go, and its place with it: Back to
  // live starts it anew, through the same start as ever (a sub picture first, then main,
  // "Catching up…" until live). A tile of the grid in Playback keeps its place: the recording
  // it plays counts against the same budget as a live stream, and Back to live has it ready.
  const place = usePlace(
    connected && playable && !ended && !held && !stagedRecording && !hold,
    grid?.slots,
    order,
    keeping ? grid.ranking : undefined,
    // In view now, not after the delay: a tile coming into view outranks the kept ones at once.
    viewing || onScreen === true,
  );
  // A tile the box refused (or lost) while it was kept out of view has been retrying with its
  // growing waits; coming into view it asks again at once, with the waits starting over.
  const [restart, setRestart] = useState(0);
  const [wasViewing, setWasViewing] = useState(false);
  if (viewing !== wasViewing) {
    setWasViewing(viewing);
    const state = shown?.state;
    if (
      viewing &&
      keeping &&
      (state === 'waiting' || state === 'reconnecting' || state === 'failed')
    ) {
      setRestart((count) => count + 1);
    }
  }
  const plays = connected && place === true && !recording;
  const gridTile = useGridTile(
    gridPlayback,
    gridRecording && onScreen === true && place === true && playable,
  );
  useEffect(() => {
    gridVideo.current = gridTile.videoRef;
  }, [gridTile.videoRef]);
  // After a scrub's release the still stays until this tile's own picture is at the released
  // moment (the grid's cap takes it away at the latest): no flash of the moment before.
  const gridPictureTime = gridTile.view.time;
  const watchLanding = useCallback(
    (onChange: () => void) =>
      scrubReleasedAt === null ? () => undefined : gridPictureTime.subscribe(onChange),
    [scrubReleasedAt, gridPictureTime],
  );
  const scrubLanded = useSyncExternalStore(
    watchLanding,
    () => scrubReleasedAt !== null && !scrubStillShown(scrubReleasedAt, gridPictureTime.value),
  );
  // The recorded picture's elements are made when the grid first plays recordings, and stay: a
  // live grid that never did carries none of them.
  const [gridShown, setGridShown] = useState(false);
  if (gridRecording && !gridShown) setGridShown(true);
  // A recording that changes stream (a preview that fetches another file, a quality chosen, a
  // hole filled from the other quality and back) loses the video's picture with its source: the
  // last frame stays on this canvas until the new source has one, then fades out over it (a
  // crossfade; none with reduced motion, see screens.module.css). The event player does the same.
  const pictureHold = (playback?.view ?? gridTile.view).pictureHold;
  const holdSource = stage?.recordedRef ?? gridTile.videoRef;
  const holdCanvasMade = Boolean(playback) || gridShown;
  usePictureHold(previewHold, pictureHold, holdSource, holdCanvasMade);
  const checkSession = grid?.checkSession;

  // The tile's sound: muted until its speaker is pressed, one tile at a time, nothing
  // remembered across reloads but the volume. A muted tile opens no audio socket and fetches no
  // audio. The grid in Playback, thumbnails and previews have no speaker.
  const speaking = sound && url === undefined && !gridRecording;
  const camera = useCameraAudio(deviceId, speaking);
  /** Playback: the sound of the footage at the picture; undefined until a listing says. */
  const heardHere = stagedRecording ? playback.view.audio : undefined;
  // Ruling: a turn belongs to the tile in one mode, live or Playback: going from one to the other
  // mutes it, as the picture changes from the camera to its recording.
  const tileKey = useId();
  const tileAudio = useTileAudio(
    `${tileKey}:${stagedRecording ? 'recording' : 'live'}`,
    // Playback before its first listing has no speaker yet (no `recorded` is live's).
    stagedRecording && heardHere === undefined ? null : camera.audio,
    stagedRecording ? (heardHere ?? null) : undefined,
  );
  const volume = useVolume();
  const soundOn = tileAudio.sound === 'on';
  // Push-to-talk: while "Hold to talk" is held, the camera's own sound is ducked in this
  // tab (its microphone would hear the voice back), and it comes back as it was at the release.
  const permissions = usePermissions();
  const canTalk = camera.audio?.talk?.supported === true && permissions.has('talk');
  const [talking, setTalking] = useState(false);
  const heardLive = soundOn && !talking;
  const feedFailed = useRef(tileAudio.feedFailed);
  useEffect(() => {
    feedFailed.current = tileAudio.feedFailed;
  }, [tileAudio.feedFailed]);
  const reloadAudio = camera.reload;
  // Live: the socket of the stream whose audio is on (not always the picture's stream).
  const liveSound =
    soundOn && !recording && camera.audio !== null && tileAudio.codec !== null
      ? liveSoundOf(camera.audio, tileAudio.codec)
      : null;
  const liveSoundUrl =
    liveSound === null || tileAudio.codec === null
      ? null
      : api.liveAudioUrl(deviceId, liveSound.role, tileAudio.codec);
  const expectedCodec = liveSound?.expectedCodec ?? null;
  const liveAudio = useMemo<LiveAudio | null>(
    () =>
      liveSoundUrl === null || expectedCodec === null
        ? null
        : {
            url: liveSoundUrl,
            expectedCodec,
            onFailed: (failure) => {
              feedFailed.current(failure);
              // The stream said it carries no sound (4004): the box may now say the camera has no
              // input, and then the speaker goes instead of saying the browser cannot play it.
              if (failure === 'unsupported') reloadAudio();
            },
          },
    [liveSoundUrl, expectedCodec, reloadAudio],
  );
  // Read when a player starts: a tile that comes back to live keeps its sound.
  const liveAudioNow = useRef(liveAudio);
  useEffect(() => {
    liveAudioNow.current = liveAudio;
  }, [liveAudio]);
  /** The address a hand-over for the sound was asked on, until it shows or fails. */
  const soundSwitch = useRef<string | null>(null);
  // Playback: the run's sound, in its one delivered format; a change is a new recorded player.
  const recordedSound =
    stagedRecording && soundOn && heardHere && camera.audio
      ? recordedFormatFor([{ audio: heardHere }], camera.audio.transcodeTarget)
      : null;
  const setRecordedSound = playback?.view.setSound;
  const recordedAudio = recordedSound?.audio ?? null;
  const recordedMime = recordedSound?.mime ?? null;
  useEffect(() => {
    setRecordedSound?.(
      recordedAudio === null || recordedMime === null
        ? null
        : {
            audio: recordedAudio,
            mime: recordedMime,
            onFailed: (failure) => {
              feedFailed.current(failure);
            },
          },
    );
  }, [setRecordedSound, recordedAudio, recordedMime]);
  const speaker = (size: 'tile' | 'bar') => (
    <SpeakerButton
      sound={tileAudio.sound}
      reason={tileAudio.reason}
      onToggle={tileAudio.toggle}
      size={size}
      volume={{ value: volume, onChange: setVolume }}
    />
  );

  // A camera started on main shows its sub stream first, decoded to the live moment at once,
  // and main takes over from it (livePlayer.ts, `leadIn`): a long group of pictures on main
  // then delays main, not the picture. Read only when a player starts, like the rest below.
  const subCodec = codecs?.sub ?? null;
  const leadIn = useMemo(
    () =>
      url === undefined && wantedRole === 'main' && hasSub
        ? { url: api.liveUrl(deviceId, 'sub'), codec: subCodec }
        : undefined,
    [url, wantedRole, hasSub, api, deviceId, subCodec],
  );
  // What the device list knows about the stream is read when a player starts. The list learns
  // it after the stream began (a camera just added), and that must not restart a playing tile:
  // the player checks the codec itself when the stream describes itself.
  const known = useRef({ codec, codecs, frameRate, address, leadIn });
  useEffect(() => {
    known.current = { codec, codecs, frameRate, address, leadIn };
  }, [codec, codecs, frameRate, address, leadIn]);
  const deviceNow = useRef(deviceId);
  useEffect(() => {
    deviceNow.current = deviceId;
  }, [deviceId]);

  // A person steering the camera's PTZ from here: the picture sits closer to the newest frame meanwhile (mse.ts,
  // PTZ_EDGE_SECONDS). Before the player below, so that a player made in the same commit starts with it.
  const steering = ptz.steering;
  const steeringNow = useRef(steering);
  useEffect(() => {
    steeringNow.current = steering;
    playerRef.current?.setLowLatency(steering);
  }, [steering]);

  useEffect(() => {
    const videos = [first.current, second.current] as const;
    if (!plays || !videos[0] || !videos[1]) return;
    const pair = [videos[0], videos[1]] as const;
    // Frames of the camera arriving are evidence that footage is written up to now: the
    // timeline draws its newest stretch on with them (liveEdge.ts).
    const frames = liveFramesMark(deviceNow.current);
    const player = new LivePlayer({
      tally,
      url: known.current.address,
      videos: pair,
      mediaSource: mediaSourceClass(),
      codec: known.current.codec,
      leadIn: known.current.leadIn,
      audio: liveAudioNow.current ?? undefined,
      createSocket,
      checkSession,
      waitForStreamMs: offline ? OFFLINE_RETRY_MS : undefined,
      frameIntervalMs:
        known.current.frameRate !== null && known.current.frameRate > 0
          ? 1000 / known.current.frameRate
          : undefined,
      onState: (state, detail) => {
        frames.receiving(state === 'playing' || state === 'catchingUp');
        setShown({ state, detail });
      },
      onFront: (index) => {
        // At once, not at the next render: the picture behind already plays, and a render that
        // comes late (a busy page) would show it some frames on. React then writes the same.
        // A picture that takes over from another fades in over it (`data-fade`); the tile's
        // very first picture has nothing to fade from and appears at once.
        const switching = pair.some(
          (video, at) => at !== index && video.hasAttribute('data-front'),
        );
        pair.forEach((video, at) => {
          if (at === index) {
            video.setAttribute('data-front', '');
            if (switching) video.setAttribute('data-fade', '');
          } else {
            video.removeAttribute('data-front');
            video.removeAttribute('data-fade');
          }
        });
        setFront(index);
      },
      onHidden: (index, hidden) => {
        // Not React's: nothing renders this attribute, so a render never undoes it.
        if (hidden) pair[index].setAttribute('data-hidden', '');
        else pair[index].removeAttribute('data-hidden');
      },
      onShowing: (at) => {
        setShowing(at);
        setNote(null);
        soundSwitch.current = null;
      },
      onSwitchFailed: (at, reason, detail) => {
        // A switch of stream is not asked while one for the sound is under way: this is its failure.
        if (soundSwitch.current !== null) {
          // Slow is no failure: the hand-over goes on, and the picture on screen meanwhile.
          if (reason === 'slow') return;
          // The new pair with the sound did not take over: the picture plays on as it was, muted.
          soundSwitch.current = null;
          feedFailed.current('socket');
          return;
        }
        setNote({ url: at, reason, detail });
      },
    });
    playerRef.current = player;
    player.setLowLatency(steeringNow.current);
    player.start();
    return () => {
      player.stop();
      frames.receiving(false);
      playerRef.current = null;
      setShowing(null);
      setNote(null);
      // What ended for good stays said; anything else starts over with the next player.
      setShown((last) => (last !== null && isFinal(last.state) ? last : null));
    };
  }, [plays, offline, createSocket, checkSession, tally, restart]);

  // The sound on or off: a new pair of the stream on screen, handed over to as a quality change
  // is, so the picture never blanks. Before the switch of stream below, so that a tile that
  // now shows another camera has let go of the sound (it is muted at once) before the new
  // camera's stream is made: that one opens no audio socket.
  const appliedAudio = useRef(liveAudio);
  useEffect(() => {
    if (appliedAudio.current === liveAudio) return;
    appliedAudio.current = liveAudio;
    const player = playerRef.current;
    // No player: the next one starts with the sound as it is then.
    if (!player) return;
    soundSwitch.current = soundSwitchAfter(
      player.setAudio(liveAudio),
      soundSwitch.current,
      liveAudio?.url ?? 'off',
    );
  }, [liveAudio]);
  // The elements: the one in front plays the sound while it is on, at the volume of this browser;
  // every other one is muted. Muting is at once, without waiting for the hand-over.
  useEffect(() => {
    hear(first.current, heardLive && !recording && front === 0, volume);
    hear(second.current, heardLive && !recording && front === 1, volume);
    hear(recordedVideo?.current ?? null, soundOn && stagedRecording, volume);
  }, [soundOn, heardLive, recording, stagedRecording, front, volume, recordedVideo]);

  // Another stream: a hand-over in the player that runs, not a new player.
  const codecOf = (role: StreamRole | null) =>
    role === null ? null : (known.current.codecs?.[role] ?? null);
  useEffect(() => {
    const player = playerRef.current;
    if (!player) {
      // A stream that ended for good says nothing about another one.
      setShown((last) => (last !== null && isFinal(last.state) ? null : last));
      return;
    }
    setNote((last) => (last !== null && last.url !== address ? null : last));
    player.switchTo(address, url === undefined ? codecOf(wantedRole) : null);
    // `wantedRole` and `url` are what `address` is made of.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [address]);

  // Opening the main stream out of sight while the user is about to ask for it.
  const mainAddress =
    prepareMain && url === undefined && streams?.includes('main') && stream !== 'main'
      ? api.liveUrl(deviceId, 'main')
      : null;
  const intent = useRef({ pressed: false, focused: false, hovered: false });
  const hoverTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const letGo = useRef(() => {
    playerRef.current?.cancelPrepared();
  });
  const prepare = () => {
    const player = playerRef.current;
    if (mainAddress === null || !player) return;
    // One prepared main stream per grid: the tile prepared before lets its own go.
    grid?.prepared?.take(letGo.current);
    player.prepare(mainAddress, codecOf('main'));
  };
  const prepareSoon = () => {
    if (hoverTimer.current !== null) return;
    hoverTimer.current = setTimeout(() => {
      hoverTimer.current = null;
      const { pressed, focused, hovered } = intent.current;
      if (pressed || focused || hovered) prepare();
    }, HOVER_PREPARE_MS);
  };
  const endPress = () => {
    if (!intent.current.pressed) return;
    intent.current.pressed = false;
    settle();
  };
  const settle = () => {
    const { pressed, focused, hovered } = intent.current;
    if (pressed || focused || hovered) return;
    playerRef.current?.cancelPrepared();
    grid?.prepared?.release(letGo.current);
  };
  useEffect(
    () => () => {
      if (hoverTimer.current !== null) clearTimeout(hoverTimer.current);
    },
    [],
  );

  // The one-camera view: its heading takes the focus when it opens.
  // The button over the picture is gone while the view is open, and takes no leave of the
  // pointer or the focus: what it knew of them is forgotten, so the way back asks for nothing.
  useEffect(() => {
    focusHeading.current = wantsHeading;
  }, [wantsHeading]);
  useEffect(() => {
    if (!staged) return;
    quietUntil.current = Date.now() + STAGE_QUIET_MS;
    // Only while the focus is where the opening left it: on this tile's own button (now gone),
    // or nowhere, as after a reload of the view's address. A view that comes up late, once the
    // user has gone on to another control, leaves the focus there.
    if (focusHeading.current && focusIsFree(figure.current)) heading.current?.focus();
    intent.current = { pressed: false, focused: false, hovered: false };
    if (hoverTimer.current !== null) clearTimeout(hoverTimer.current);
    hoverTimer.current = null;
  }, [staged]);

  let state: TileState = 'connecting';
  if (held) state = 'held';
  else if (!playable) state = 'unsupported';
  else if (shown !== null && ended) state = shown.state;
  else if (onScreen === false && !connected) state = 'paused';
  // Only a grid has a limit; a tile on its own waits only for its short delay on screen.
  else if (place === false && grid !== null) state = 'limit';
  else if (shown !== null) state = shown.state;
  if (stagedRecording) {
    // The recording's picture counts as playing; it is never called live (see describePlayback).
    state = PICTURE_STATES.has(playback.view.state) ? 'playing' : 'connecting';
  } else if (gridRecording && state !== 'unsupported' && state !== 'held') {
    if (onScreen === false) state = 'paused';
    else if (place === false && grid !== null) state = 'limit';
    else if (gridTile.noRecording) state = 'noRecording';
    else state = PICTURE_STATES.has(gridTile.view.state) ? 'playing' : 'connecting';
  }
  const timeLabel = recordedTime === null ? null : clock.clock(recordedTime);
  const { label, explanation, tone } = stagedRecording
    ? describePlayback(
        playback.view.state,
        playback.view.detail,
        timeLabel,
        playback.view.previewing,
      )
    : gridRecording && state !== 'unsupported' && state !== 'held'
      ? describeGridPlayback(state, gridTile.view, timeLabel, grid?.slots.max ?? 0)
      : describe(
          state,
          // Without a media source there is no codec to name: no browser on this device plays any.
          playable ? shown?.detail : mediaSourceClass() === null ? undefined : (codec ?? undefined),
          grid?.slots.max ?? 0,
          offline,
          deviceStatus,
        );

  // Back to live: the last picture of the recording stays up, held as a still frame, until the
  // live picture is there to take over, so that the screen is never blank in between.
  const [leavingShown, setLeavingShown] = useState(false);
  const wasRecording = useRef(false);
  const recordedRef = stage?.recordedRef ?? gridTile.videoRef;
  useEffect(() => {
    if (wasRecording.current && !recording) {
      if (holdFrame(recordedRef.current, leaving.current)) {
        setLeavingShown(true);
      }
    }
    wasRecording.current = recording;
  }, [recording, recordedRef]);
  // The live picture is there: the held frame goes, and stays gone.
  if (leavingShown && (state === 'playing' || state === 'unsupported' || state === 'signedOut')) {
    setLeavingShown(false);
  }
  useEffect(() => {
    if (!leavingShown) return;
    const timer = setTimeout(() => {
      setLeavingShown(false);
    }, LEAVING_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [leavingShown]);
  const showingRole = roleOf(showing);
  const noteText =
    note !== null && note.url === address && showingRole !== null && showingRole !== stream
      ? switchNote(stream, showingRole, note.reason, note.detail)
      : null;

  // One polite region for the whole grid says what changed, and only for the tile in use.
  const announce = grid?.announce;
  // A recording's label carries the time, which ticks: only the word is said.
  const spoken = recording
    ? label.startsWith('Playback')
      ? 'Playback'
      : label.startsWith('Preview')
        ? 'Preview'
        : label
    : label;
  useEffect(() => {
    if (Date.now() < quietUntil.current) return;
    if (announce && figure.current?.contains(document.activeElement)) {
      announce(noteText === null ? `${name}: ${spoken}` : `${name}: ${spoken}. ${noteText}`);
    }
  }, [announce, name, spoken, noteText]);

  // The time of the recorded picture, written to the figure as it changes (no render for it), so
  // that a test of a real box can read where each tile of the grid is.
  const pictureTime = gridTile.view.time;
  useEffect(() => {
    const node = figure.current;
    if (!gridRecording || !node) return;
    const write = () => {
      if (pictureTime.value === null) delete node.dataset.pictureMs;
      else node.dataset.pictureMs = String(Math.round(pictureTime.value));
    };
    write();
    const unsubscribe = pictureTime.subscribe(write);
    return () => {
      unsubscribe();
      delete node.dataset.pictureMs;
    };
  }, [gridRecording, pictureTime]);

  const roles = !staged && streams && onStreamChange && streams.length > 1 ? streams : null;
  const videoProps = (index: 0 | 1) => ({
    className: styles.tileVideo,
    'data-front': index === front ? '' : undefined,
    'aria-label': index === front && !recording ? `Live view of ${name}` : undefined,
    'aria-hidden': index === front && !recording ? undefined : true,
  });
  // Said beside the name: why the recording is not what was asked for (footage skipped, or its
  // end). A live stream that fell back is said on the quality switch or the tile's badge instead.
  const recordingNote =
    stagedRecording && playback.view.state === 'ended'
      ? 'The recording ends here.'
      : stagedRecording && playback.view.state === 'caughtUp'
        ? 'Caught up with the recording: waiting for more.'
        : null;
  const shownNote = stagedRecording
    ? playback.view.previewing === 'none'
      ? // Dragging the handle through a gap: the frame held, and nothing else to say.
        'No recording'
      : [playback.view.note, recordingNote].filter(Boolean).join(' ') || null
    : null;
  // The live picture fell back to the other stream: the bar's quality switch keeps the choice
  // with a mark and the reason; picked again, it asks for the stream once more.
  const fallbackReason = !recording && note !== null ? noteText : null;
  const retryable = note !== null && canRetry(note.reason);
  const retrySwitch = () => {
    // A new switch lets go of everything the one before held (livePlayer.ts, `begin`).
    setNote(null);
    playerRef.current?.switchTo(address, codecOf(wantedRole));
  };
  const fallbackBadge =
    fallbackReason !== null && showingRole !== null
      ? { text: showingRole === 'sub' ? 'LQ' : 'HQ', reason: fallbackReason }
      : undefined;
  // What of the label is seen (tileLabels.ts). Only the live picture is "Live": a recording, a
  // catch-up, a wait or a problem all show whatever the setting.
  const labelShown = labelView(
    labels,
    state === 'playing' && !recording && shownNote === null,
    isEngaged(engagement) && !quiet,
  );
  const nameText =
    href === undefined ? (
      name
    ) : (
      <a
        href={href}
        className={styles.tileLink}
        title={linkTitle ?? `Recordings of ${name}`}
        onClick={
          onLinkClick === undefined
            ? undefined
            : (event) => {
                // A new tab or window keeps the address; a plain click is the screen's.
                if (
                  event.button !== 0 ||
                  event.ctrlKey ||
                  event.metaKey ||
                  event.shiftKey ||
                  event.altKey
                ) {
                  return;
                }
                event.preventDefault();
                onLinkClick();
              }
        }
      >
        {name}
      </a>
    );

  return (
    // The figure only listens, to know when the pointer, the focus or a tap is on the tile; it
    // is no control (the button over the picture is).
    <figure
      ref={figure}
      className={staged ? `${styles.tile} ${styles.tileStaged}` : styles.tile}
      {...engage}
      // A touch or the keyboard on the tile, for its controls that show on a touch screen (CSS).
      data-engaged={isEngaged(engagement) && !quiet ? '' : undefined}
      data-fit={fit}
      data-dim={dim ? undefined : 'off'}
      data-state={state}
      data-preview={stagedRecording ? (playback.view.previewing ?? undefined) : undefined}
      data-mode={
        staged ? (recording ? 'playback' : 'live') : gridRecording ? 'playback' : undefined
      }
      data-showing={showingRole ?? undefined}
      data-device={deviceId}
      data-panel={stage?.panelOpen ? '' : undefined}
      aria-labelledby={captionId}
    >
      {/*
        Two videos, one in front: the next connection gets its picture ready in the one behind
        (see livePlayer.ts). Muted and inline, so that browsers let them start by themselves;
        the one in front is unmuted while the tile's sound is on (the speaker, an effect above).
      */}
      <div
        ref={pictureRef}
        className={styles.tilePicture}
        // The large picture is a region of its own: it takes the zoom (wheel, touch, keys).
        data-zoomable={staged || zoomable ? '' : undefined}
        // PTZ click to move: the pointer says that a click moves the camera.
        style={
          ptz.clickToMove || ptz.followMode || calibration.picking
            ? { cursor: 'crosshair' }
            : undefined
        }
        data-click-to-move={ptz.clickToMove ? '' : undefined}
        // PTZ's Pick a target, or calibration's pick: a touch of the picture picks, never swipes.
        data-picking={ptz.followMode || calibration.picking ? '' : undefined}
        // A pan takes the pointer from the button, which then never sees it lift: the press ends here.
        onPointerUp={endPress}
        onPointerCancel={endPress}
        onLostPointerCapture={endPress}
        tabIndex={staged ? 0 : undefined}
        role={staged ? 'group' : undefined}
        aria-label={staged ? pictureLabel(name) : undefined}
      >
        {/* Every picture is in this box, so the zoom moves them together and they line up. */}
        <div ref={layerRef} className={styles.tileZoom}>
          <video ref={first} {...videoProps(0)} muted playsInline disableRemotePlayback />
          <video ref={second} {...videoProps(1)} muted playsInline disableRemotePlayback />
          {(playback || gridShown) && (
            // The recording's picture: always there on the large tile (the player needs an element
            // to start on), and seen only in Playback.
            <video
              ref={recordedRef}
              className={`${styles.tileVideo} ${styles.tileRecorded}`}
              aria-label={recording ? `Recording of ${name}` : undefined}
              aria-hidden={recording ? undefined : true}
              muted
              playsInline
              disableRemotePlayback
            />
          )}
          {holdCanvasMade && (
            <canvas
              ref={previewHold}
              className={`${styles.stageHold} ${styles.stageHoldFade}`}
              data-testid="preview-hold"
              aria-hidden="true"
            />
          )}
          {stagedRecording && (
            // 32× and above: the keyframe of the walk, over the video, which is not played
            // (video/keyframeWalk.ts). Its picture is held on leaving, until the video has one.
            <HeldPicture
              className={`${styles.stageHold} ${styles.tileScrubStill}`}
              testId="keyframe-picture"
              src={playback.view.keyframe ?? null}
              {...(playback.view.keyframeShown ? { onShown: playback.view.keyframeShown } : {})}
            />
          )}
          {(playback || gridShown) && (
            <canvas
              ref={leaving}
              className={styles.stageHold}
              data-held={leavingShown ? '' : undefined}
              aria-hidden="true"
            />
          )}
          <HeldPicture
            className={`${styles.stageHold} ${styles.tileScrubStill}`}
            testId="scrub-still"
            src={scrubLanded ? null : scrubStill}
          />
          {stage && !recording && (
            <canvas
              ref={holdCanvas}
              className={styles.stageHold}
              data-held={stage.pause?.at != null ? '' : undefined}
              aria-hidden="true"
            />
          )}
          {follow.following && follow.target !== null && !recording && (
            <FollowBracket
              target={follow.target}
              label={follow.label ?? ''}
              place={(point) => zoomStore.boxAt(point)}
            />
          )}
          {calibrating && calibration.mark !== null && (
            <PtzCalibrationMark at={calibration.mark} place={(point) => zoomStore.boxAt(point)} />
          )}
          {/* Last: over every picture of the box, and moved by the zoom with them. */}
          <PrivacyMaskLayer masks={masks} place={(point) => zoomStore.boxAt(point)} />
        </div>
        {onOpen && !staged && (
          <button
            type="button"
            className={styles.tileOpen}
            data-open=""
            tabIndex={openTabIndex}
            aria-label={`Show ${name} large`}
            onClick={onOpen}
            onPointerDown={() => {
              intent.current.pressed = true;
              prepare();
            }}
            onPointerUp={() => {
              intent.current.pressed = false;
            }}
            onPointerCancel={() => {
              intent.current.pressed = false;
              settle();
            }}
            onPointerEnter={(event) => {
              if (event.pointerType !== 'mouse') return;
              intent.current.hovered = true;
              prepareSoon();
            }}
            onPointerLeave={() => {
              intent.current.hovered = false;
              intent.current.pressed = false;
              settle();
            }}
            onFocus={(event) => {
              // The focus given back on the way out of the one-camera view asks for nothing.
              if (event.currentTarget.dataset.returning !== undefined) return;
              intent.current.focused = true;
              prepareSoon();
            }}
            onBlur={() => {
              intent.current.focused = false;
              settle();
            }}
          />
        )}
      </div>
      {zonesHere && (
        <ZoneStageHost
          store={zoomStore}
          onHost={zoneStage.setHost}
          className={styles.tilePicture}
        />
      )}
      {staged && stage.replay !== undefined && stage.replay !== null && (
        <ReplayStageHost store={zoomStore} className={styles.tilePicture}>
          {stage.replay}
        </ReplayStageHost>
      )}
      {(staged || zoomable) && <ZoomMinimap store={zoomStore} compact={!staged} />}
      {staged && stage.swipe}
      {zoomable && !staged && (
        <ZoomBadge
          store={zoomStore}
          name={name}
          lowQuality={lowQuality && stream === 'sub'}
          fallback={fallbackBadge}
        />
      )}
      {staged && !recording && ptz.masked && (
        // A camera with a privacy mask does not turn: no pad whose every press fails, the reason instead.
        <span
          className={`${styles.pictureBadge} ${styles.fillBadge}`}
          role="img"
          title={t('ptzSwitch.maskedHint')}
          aria-label={t('ptzSwitch.maskedHint')}
        >
          {t('ptzSwitch.masked')}
        </span>
      )}
      {!staged && fallbackBadge !== undefined && (
        // A tile of the grid has no quality switch: the stream it shows, small, at the top right
        // (the name is at the top left), the reason on its tooltip and in its name; the polite
        // region says it once too, for the tile in use. A zoomed tile's badge says it instead.
        <span
          className={`${styles.pictureBadge} ${styles.fillBadge} ${styles.fallbackBadge}`}
          role="img"
          title={fallbackBadge.reason}
          aria-label={fallbackBadge.reason}
          data-testid="fallback-badge"
        >
          {fallbackBadge.text}
        </span>
      )}
      {!recording && (
        // Following: every viewer of the camera sees it; Stop and the end only a user who may move it, shown large.
        <FollowBadge
          deviceId={deviceId}
          follow={ptz.followable ? follow : undefined}
          autoFollow={autoFollow}
        />
      )}
      {stagedRecording && playback.view.filling && (
        // Low quality plays over a hole of the high quality stream (a stall of the camera). The bar
        // keeps showing the quality asked for; this says what is on the picture.
        <span
          className={`${styles.pictureBadge} ${styles.fillBadge}`}
          role="img"
          title={FILL_WORDS}
          aria-label={FILL_WORDS}
          data-testid="fill-badge"
        >
          LQ
        </span>
      )}
      {/* While calibrating, its guide takes the place of the PTZ controls and the presets: nothing else moves the camera. */}
      {staged &&
        !recording &&
        (calibrating ? (
          <PtzCalibrationPanel calibration={calibration} />
        ) : (
          <PtzLayer control={ptz} />
        ))}
      <figcaption
        className={staged ? `${styles.tileCaption} ${styles.stageCaption}` : styles.tileCaption}
        // Faded, never removed: the text stays in the page for a screen reader (liveview.labels).
        data-labels={labels}
        data-visible={labelShown.visible ? '' : undefined}
        data-badge={labelShown.badge ? '' : undefined}
        // Live but not plainly live ("Catching up…", "Connecting…"): on a phone held upright the
        // name row under the picture says it in words. Playback never does:
        // the timeline has the time.
        data-words={!recording && state !== 'playing' ? '' : undefined}
      >
        {staged ? (
          <h2
            ref={heading}
            id={captionId}
            tabIndex={-1}
            className={labelShown.name ? styles.stageHeading : `${styles.stageHeading} sr-only`}
          >
            {nameText}
          </h2>
        ) : (
          <span
            id={captionId}
            className={showName && labelShown.name ? styles.tileName : 'sr-only'}
          >
            {nameText}
          </span>
        )}
        <span className={labelShown.status ? styles.tileState : `${styles.tileState} sr-only`}>
          <StatusDot tone={tone} />
          <span>{label}</span>
        </span>
        {shownNote !== null && <span className={styles.tileNote}>{shownNote}</span>}
      </figcaption>
      {staged && statsOn && (
        <StatsOverlay
          deviceId={deviceId}
          role={stagedRecording ? playback.view.role : stream}
          recording={stagedRecording}
          video={() =>
            stagedRecording
              ? recordedRef.current
              : ([first.current, second.current].find((video) =>
                  video?.hasAttribute('data-front'),
                ) ?? null)
          }
          tally={stagedRecording ? undefined : tally}
          latency={
            stagedRecording ? undefined : () => playerRef.current?.liveLatencySeconds() ?? null
          }
          segment={stagedRecording ? () => playback.view.lastFetch?.() ?? null : undefined}
          sound={() =>
            stagedRecording
              ? recordedSoundReading(
                  camera.audio,
                  tileAudio.sound,
                  tileAudio.reason,
                  recordedSound?.audio ?? null,
                  heardHere,
                  playback.view.soundFiles?.() ?? null,
                )
              : liveSoundReading(
                  camera.audio,
                  tileAudio.sound,
                  tileAudio.reason,
                  tileAudio.codec,
                  playerRef.current?.soundReading() ?? null,
                )
          }
          onClose={() => {
            setStatsOn(false);
          }}
        />
      )}
      {stagedRecording && (
        <PlaybackControls
          name={name}
          figure={figure}
          fullscreen={fullscreen}
          playback={playback.view}
          coverage={playback.coverage}
          fallbackAt={playback.at}
          neighbours={playback.neighbours}
          onLive={playback.onLive}
          caseCamera={deviceId}
          range={playback.range}
          streams={streams ?? []}
          zoom={zoomStore}
          onQuality={playback.onQuality}
          announce={grid?.announce}
          speaker={speaking ? speaker('bar') : undefined}
          onPtz={
            ptzInPlayback
              ? () => {
                  writeShown(true);
                  playback.onLive();
                }
              : undefined
          }
          settings={stage?.settings}
        />
      )}
      {stage && !recording && (
        <StageControls
          name={name}
          figure={figure}
          fullscreen={fullscreen}
          frontVideo={frontVideo}
          picture={state === 'playing'}
          hold={holdCanvas}
          zoom={zoomStore}
          pause={stage.pause}
          quality={
            stage.quality && {
              ...stage.quality,
              fallback:
                fallbackReason === null
                  ? undefined
                  : {
                      reason: fallbackReason,
                      retry: retryable ? retrySwitch : undefined,
                      // Slow is no failure: the main stream takes over by itself, so the dot on HQ says it alone.
                      quiet: note?.reason === 'slow',
                    },
            }
          }
          ptz={
            ptz.offer === null || calibrating
              ? undefined
              : {
                  shown: ptz.shown,
                  onChange: ptz.setShown,
                  lens: ptz.offer.zoom,
                  control: ptz,
                  // Its zones paused (position unknown): one small dot on PTZ, the time to resume in its tooltip only.
                  status: ptz.positionUnknown
                    ? {
                        tone: 'warning',
                        name: t('liveFollow.ptzZonesPaused'),
                        tip: (now: number) =>
                          zonesPausedText(
                            ptz.zonesResumeAt === null ? null : ptz.zonesResumeAt - now,
                            t,
                          ),
                      }
                    : undefined,
                }
          }
          announce={grid?.announce}
          speaker={speaking ? speaker('bar') : undefined}
          talk={
            speaking && canTalk ? (
              <TalkButton deviceId={deviceId} announce={grid?.announce} onTalking={setTalking} />
            ) : undefined
          }
          talkSettings={speaking && canTalk ? <TalkSettingsButton /> : undefined}
          settings={stage.settings}
          // A step back from live is a seek into Playback, as a moment picked on the scroller is.
          seekBack={
            stage.playback
              ? (stepMs) => {
                  stage.playback?.view.seek(Date.now() - stepMs);
                }
              : undefined
          }
        />
      )}
      {explanation !== undefined && (
        <p className={styles.tileMessage}>
          <span className={styles.tileMessageFull}>{explanation}</span>
          {/* A small tile has no room for the sentence: an icon and two words, the sentence in the tooltip. */}
          <span
            className={styles.tileMessageShort}
            aria-hidden="true"
            data-sweep=""
            title={explanation}
          >
            <Icon icon={VideoOff} />
            <span>No picture</span>
          </span>
        </p>
      )}
      {roles && onStreamChange && (
        <SegmentedControl
          label={`Stream of ${name}`}
          className={styles.tileSwitch}
          options={(['sub', 'main'] as const)
            .filter((role) => roles.includes(role))
            .map((role) => ({ value: role, label: STREAM_LABEL[role] }))}
          value={stream}
          onChange={onStreamChange}
        />
      )}
      {speaking && !staged && tileAudio.sound !== 'none' && (
        // The speaker in the tile's corner, over the button that opens the tile; the one-camera
        // view has it in its bar instead.
        <span className={audioStyles.tileSpeaker} data-on={soundOn ? '' : undefined}>
          {speaker('tile')}
        </span>
      )}
    </figure>
  );
}
