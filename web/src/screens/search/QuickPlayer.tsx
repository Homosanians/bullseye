import {
  ChevronLeft,
  ChevronRight,
  Download,
  ListVideo,
  LoaderCircle,
  Pause,
  Play,
  SquareArrowOutUpRight,
  StepBack,
  StepForward,
} from 'lucide-react';
import {
  useCallback,
  useEffect,
  useEffectEvent,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { useConnectionState, useReconnected } from '../../api/connection';
import { useApi } from '../../api/context';
import { SpeakerButton } from '../../audio/SpeakerButton';
import { useRecordedSound } from '../../audio/useRecordedSound';
import { setVolume } from '../../audio/volume';
import { usePermissions } from '../../api/permissions';
import { useEventLeadIn } from '../../events/playFrom';
import type { Coverage, DeviceStream, EventHit, StreamRole } from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { usePictureBusy } from '../../components/PictureBusy';
import { Status } from '../../components/Status';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { useSettledSay } from '../../components/useWheelNotches';
import type { PlaybackState } from '../../video/recordedPlayer';
import type { Point, View } from '../../video/zoom';
import { FILL_WORDS } from '../holeFill';
import { liveHref } from '../liveAddress';
import type { LoadedCoverage } from '../nextFootage';
import { usePlayback, useTime } from '../playback';
import { rememberRecordedChoice, wantedRecordedRole } from '../recordedQuality';
import { footageOf, nextSpeed, speedText, type PlaybackSpeed } from '../stepping';
import { holdFrame } from '../StageControls';
import { usePictureHold } from '../usePictureHold';
import { StageMenuButton } from '../StageMenuButton';
import { pictureLabel, useStageZoom } from '../useStageZoom';
import { PrivacyMaskLayer } from '../../video/PrivacyMaskLayer';
import { usePrivacyMasks } from '../../video/privacyMasks';
import { useZoneClock } from '../useZoneClock';
import { ZoomBadge, ZoomControl } from '../ZoomControl';
import { downloadNote, MAX_CLIP_MS, useClipDownload } from './clipDownload';
import { AddToCaseButton } from '../cases/AddToCaseDialog';
import { eventHref } from '../events/eventsAddress';
import {
  CLIP_SPEEDS,
  clipGrows,
  clipPositionMs,
  clipWindowOf,
  holesIn,
  playWindowOf,
  readClipSpeed,
  writeClipSpeed,
  type PlayWindow,
} from './clipWindow';
import { ScrubBar } from './ScrubBar';
import { accessOf, kindWords, whyNoPlay, type ResultAccess } from './searchWords';
import styles from './search.module.css';

/**
 * What the player says of its state. Never a loading line: a wait keeps the last frame with the busy spinner
 * over it (README rule 24).
 */
const STATE_WORDS: Partial<Record<PlaybackState, string>> = {
  nothing: 'No footage at this time.',
  ended: 'End of recording.',
};

/**
 * The states that wait on the box: past --motion-busy-delay the busy spinner shows over the last
 * frame (`usePictureBusy`), never on the play button, which always answers. Not `caughtUp` (an
 * event still going on, played up to what is written): its picture is up and it comes and goes
 * with `playing`; it says nothing either.
 */
const WAITING_STATES: ReadonlySet<PlaybackState> = new Set(['idle', 'loading']);

/** The quality chip's word, and its tooltip's. */
const QUALITY_SHORT: Record<StreamRole, string> = { main: 'HQ', sub: 'LQ' };
const QUALITY_WORDS: Record<StreamRole, string> = {
  main: 'High quality (main stream)',
  sub: 'Low quality (sub stream)',
};

const NO_STREAMS: readonly DeviceStream[] = [];

/** Keys typed into a field are the field's, not the player's. */
function typing(event: KeyboardEvent): boolean {
  const target = event.target as HTMLElement;
  return (
    target.isContentEditable ||
    ['INPUT', 'SELECT', 'TEXTAREA'].includes(target.tagName) ||
    ['combobox', 'listbox', 'option', 'menu', 'menuitem', 'menuitemradio'].includes(
      target.getAttribute('role') ?? '',
    )
  );
}

/** The items either side of the one played, and what they are called. */
export interface PlayerNeighbours {
  /** "event" or "clip". */
  noun: string;
  /** Said after the noun in the tooltips: ", older" for the results of a search. */
  previousWords?: string;
  nextWords?: string;
  onPrevious: (() => void) | null;
  onNext: (() => void) | null;
}

export interface ClipPlayerProps {
  /** The dialog's title: the camera. */
  title: string;
  /** A line above the picture (the event's kind), if any. */
  facts?: ReactNode;
  cameraId: string | null;
  /** The camera's streams: which qualities it has, and the frame rate the box measured of each. */
  streams: readonly DeviceStream[];
  /**
   * The window played, or the window as of a moment (an event's, which ends at now while it goes
   * on): the player of each item reads now as it opens it, so a pane that stays while another
   * item is chosen never cuts the new one at an older now.
   */
  window: PlayWindow | ((nowMs: number) => PlayWindow);
  /**
   * The window grows with now (an event still going on, or one that ended less than its
   * post-roll ago): it is worked out again each second while this says so, as of that second.
   * Playback stops at the window's end only once it has stopped growing.
   */
  growing?: boolean | ((nowMs: number) => boolean);
  /** Whether the footage can be played; why not is said in its place. */
  access: ResultAccess;
  /** The stream Download takes; omitted, main where it has footage of the window, else sub. */
  downloadStream?: StreamRole;
  /** Where a download over 30 minutes is to be had instead. */
  tooLongWords: string;
  neighbours: PlayerNeighbours;
  onClose: () => void;
  /**
   * Where it is drawn: `dialog` (the default) a modal on a wide screen and a sheet on a phone;
   * `pane` in the page, beside a list (the Events page's right column), with no close.
   */
  frame?: 'dialog' | 'pane';
  /** The facts and actions under the player (in a dialog, an alert's actions only). */
  details?: ReactNode;
  /**
   * The event the item is, or was added from: Add to case keeps it with the clip. Null or absent
   * for a span of time with no event (a case's clip of a time range, a module's own result).
   */
  eventId?: string | null;
  /**
   * The header has Open event, to the event's details on the Events page (a case's clip, whose
   * player has no details of its own). Only where `eventId` is set; the Events page's own player
   * leaves it off, since its details are already there.
   */
  opensEvent?: boolean;
  /**
   * False: no Add to case on a phone (a case's own player). The sheet's title bar holds the camera's
   * name and the actions on one row; with Open event there was no room left for the name, which is
   * the only thing there that says what plays. A clip already in a case is seldom added to another.
   */
  addsToCaseOnPhone?: boolean;
}

/**
 * Plays a window of a camera's recording (an event's clip window in Search, a clip of a case),
 * with a scrub bar of the window and the time beside it, one row of play and pause, a frame back
 * and forward, the speed, the sound and the quality (Auto plays HQ, and LQ over a hole of HQ, as
 * Playback does), and in the frame's header the items either side, the window as an MP4 and the
 * way on to the timeline (design-system/components.md › Player controls). A modal on a wide screen,
 * a sheet on a phone, or a pane in the page (`frame="pane"`): one player, three frames. Footage
 * that cannot be played builds no player and says why. Closing (or another item in a pane) stops
 * the player and lets go of it.
 */
export function ClipPlayer(props: ClipPlayerProps & { playerKey: string }) {
  const phone = useMediaQuery(PHONE_QUERY);
  const {
    playerKey,
    onClose,
    title,
    frame = 'dialog',
    details,
    addsToCaseOnPhone = true,
    ...rest
  } = props;
  // The zoom outlives the player of one item: the next item of the same camera opens as it was.
  const keptZoom = useRef<KeptZoom | null>(null);
  // The last frame of the item before, held over the next item's picture until it has its own
  // (the last frame stays on screen while another event loads). Of the same
  // camera only, as Playback's hold: another camera's picture is not the next one.
  const keptFrame = useRef<KeptFrame | null>(null);
  // The header's actions (the items either side, the download, the timeline) are the player's,
  // drawn into the frame's title bar: the frame stays while another item plays.
  const [header, setHeader] = useState<HTMLDivElement | null>(null);
  const { noun, onPrevious, onNext, previousWords = '', nextWords = '' } = rest.neighbours;
  const actions = (
    <div
      ref={setHeader}
      className={styles.playerHeader}
      role="group"
      aria-label={`${noun.charAt(0).toUpperCase()}${noun.slice(1)} actions`}
    >
      {/* The frame's own, not the item's player's: a pressed arrow is still there, and has the focus, at the next item.
          With nowhere to go it only says so: switched off it would lose the focus, and the player's keys with it. */}
      <button
        type="button"
        className={styles.playerButton}
        data-trap-skip=""
        aria-disabled={onPrevious === null || undefined}
        aria-label={`Previous ${noun}`}
        title={`Previous ${noun}${previousWords} ([)`}
        onClick={() => {
          onPrevious?.();
        }}
      >
        <Icon icon={ChevronLeft} />
      </button>
      <button
        type="button"
        className={styles.playerButton}
        data-trap-skip=""
        aria-disabled={onNext === null || undefined}
        aria-label={`Next ${noun}`}
        title={`Next ${noun}${nextWords} (])`}
        onClick={() => {
          onNext?.();
        }}
      >
        <Icon icon={ChevronRight} />
      </button>
    </div>
  );
  const body = (
    <PlayerBody
      key={playerKey}
      title={title}
      header={header}
      keptZoomRef={keptZoom}
      keptFrameRef={keptFrame}
      addsToCase={addsToCaseOnPhone || !phone}
      {...rest}
    />
  );
  if (frame === 'pane') {
    return (
      <section className={styles.playerPane} aria-label={title}>
        <div className={styles.playerPaneHead}>
          <h2 className={styles.playerPaneTitle} title={title}>
            {title}
          </h2>
          {actions}
        </div>
        {body}
        {details}
      </section>
    );
  }
  return phone ? (
    <BottomSheet title={title} onClose={onClose} headerActions={actions}>
      {body}
      {details}
    </BottomSheet>
  ) : (
    <Modal title={title} size="wide" onClose={onClose} headerActions={actions}>
      {body}
      {details}
    </Modal>
  );
}

/** The last frame of the item played, an off-screen copy, and its camera. */
interface KeptFrame {
  cameraId: string | null;
  canvas: HTMLCanvasElement;
}

/** The zoom of the last item played, and its camera. */
interface KeptZoom {
  cameraId: string | null;
  view: View;
}

/** Copies a picture (a video's frame, or a held copy of one) onto a canvas; false when there is none. */
function copyFrame(from: HTMLVideoElement | HTMLCanvasElement, to: HTMLCanvasElement): boolean {
  if (from instanceof HTMLVideoElement) return holdFrame(from, to);
  if (from.width === 0 || from.height === 0) return false;
  let context: CanvasRenderingContext2D | null = null;
  try {
    context = to.getContext('2d');
  } catch {
    return false;
  }
  if (!context) return false;
  to.width = from.width;
  to.height = from.height;
  context.drawImage(from, 0, 0);
  return true;
}

/** No PTZ in a recording: a double-click toggles the zoom, never centres a camera. */
const NO_CENTERING: RefObject<((point: Point, client?: Point) => void) | null> = { current: null };

/** A length of footage as a player says it: "0:07", "12:30", "1:02:03". */
export function clipTimeText(ms: number): string {
  const total = Math.max(0, Math.floor(ms / 1000));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const seconds = String(total % 60).padStart(2, '0');
  return hours > 0
    ? `${String(hours)}:${String(minutes).padStart(2, '0')}:${seconds}`
    : `${String(minutes)}:${seconds}`;
}

export interface QuickPlayerProps {
  hit: EventHit;
  cameraName: string;
  /** After the kind: the group of a Bullseye detection ("Bullseye motion"); null for the camera's. */
  tag: string | null;
  /** The camera's streams, with the frame rate the box measured of each. */
  streams?: readonly DeviceStream[];
  /** The result below this one in the list (older), and the one above it (newer). */
  previous?: EventHit | null;
  next?: EventHit | null;
  /** Opens another result in this player. */
  onGo?: (hit: EventHit) => void;
  onClose: () => void;
  /** A modal (or a phone's sheet), or a pane in the page; see `ClipPlayer`. */
  frame?: 'dialog' | 'pane';
  /** In a pane: the facts and actions under the player. */
  details?: ReactNode;
  /**
   * What the result is, in the words of the module that listed it ("Scene, 4:24 AM to 6:53 AM"),
   * in place of the kind and its tag: a module's own result that is no detector's event.
   */
  what?: string;
}

/** The player of a search result: its clip window, from the camera's pre-roll before the event to its post-roll after. */
export function QuickPlayer({
  hit,
  cameraName,
  tag,
  streams = NO_STREAMS,
  previous = null,
  next = null,
  onGo,
  onClose,
  frame = 'dialog',
  details,
  what,
}: QuickPlayerProps) {
  const { event } = hit;
  const leadInMs = useEventLeadIn();
  // The window is worked out against now by the player of each event, which reads now as it opens
  // it (a pane keeps its frame while another event is chosen); an event still going on grows.
  const window = (nowMs: number) => playWindowOf(clipWindowOf(hit, nowMs), leadInMs);
  return (
    <ClipPlayer
      playerKey={event.id}
      title={cameraName}
      facts={
        what !== undefined ? (
          <span>{what}</span>
        ) : (
          <>
            <span>{kindWords(event.kind)}</span>{' '}
            {tag !== null && <span className={styles.source}>{tag}</span>}
          </>
        )
      }
      cameraId={event.cameraId}
      streams={streams}
      window={window}
      growing={(nowMs) => clipGrows(hit, nowMs)}
      access={accessOf(hit)}
      tooLongWords="A clip is at most 30 minutes long. Add a longer span to a case and download the case."
      neighbours={{
        noun: 'event',
        previousWords: ', older',
        nextWords: ', newer',
        onPrevious: previous === null ? null : () => onGo?.(previous),
        onNext: next === null ? null : () => onGo?.(next),
      }}
      onClose={onClose}
      frame={frame}
      details={details}
      // A feed row's id is not its event's: the event is what Open event and a link resolve.
      // A module's own result (a scene) is no event, so its clip keeps none.
      eventId={what !== undefined ? null : (hit.feedRow?.eventId ?? event.id)}
    />
  );
}

function PlayerBody({
  title,
  facts,
  cameraId,
  streams,
  window: windowAt,
  growing = false,
  access,
  downloadStream,
  tooLongWords,
  neighbours,
  header,
  keptZoomRef,
  keptFrameRef,
  eventId = null,
  opensEvent = false,
  addsToCase,
}: Omit<ClipPlayerProps, 'onClose' | 'frame' | 'details' | 'addsToCaseOnPhone'> & {
  /** Add to case is in the header. */
  addsToCase: boolean;
  /** The frame's header, where the items either side, the download and the timeline go. */
  header: HTMLElement | null;
  /** The zoom the frame keeps across its items. */
  keptZoomRef: RefObject<KeptZoom | null>;
  /** The last frame the frame keeps across its items: an off-screen copy, or null. */
  keptFrameRef: RefObject<KeptFrame | null>;
}) {
  // Now as this item was opened, and each second after while its window grows.
  const [nowMs, setNowMs] = useState(() => Date.now());
  const grows = typeof growing === 'function' ? growing(nowMs) : growing;
  useEffect(() => {
    if (!grows) return;
    const timer = setInterval(() => {
      setNowMs(Date.now());
    }, 1000);
    return () => {
      clearInterval(timer);
    };
  }, [grows]);
  const clip = typeof windowAt === 'function' ? windowAt(nowMs) : windowAt;
  const api = useApi();
  const { has } = usePermissions();
  const clock = useZoneClock();
  const playable = access === 'play' && cameraId !== null;
  const fromMs = clip.fromMs;
  const roles = useMemo(() => streams.map((stream) => stream.role), [streams]);
  const device = useMemo(
    () => (playable ? { id: cameraId, streams: [...streams] } : null),
    [playable, cameraId, streams],
  );

  // The quality: the one Playback remembers for this camera, else HQ where it has footage.
  // Streams not known (the device list has not come): HQ is asked for.
  const [wanted, setWanted] = useState<StreamRole>(() =>
    wantedRecordedRole(cameraId ?? '', roles.length === 0 ? ['main', 'sub'] : roles),
  );

  // The coverage of the window, for the holes on the bar and the choice of stream. Asked as the
  // item opens, and again once a growing window is whole: while it grows its last part is being
  // recorded, not missing; once whole, a gap there (the camera dropped in the post-roll) is drawn.
  const [openedToMs] = useState(clip.toMs);
  const coverageToMs = grows ? openedToMs : clip.toMs;
  const [coverage, setCoverage] = useState<Coverage | null>(null);
  const loaded = useRef<LoadedCoverage | null>(null);
  useEffect(() => {
    if (!playable) return;
    let live = true;
    const toMs = coverageToMs;
    api
      .getCoverage(cameraId, {
        from: new Date(fromMs).toISOString(),
        to: new Date(toMs).toISOString(),
      })
      .then(
        (value) => {
          if (!live) return;
          loaded.current = { deviceId: cameraId, fromMs, toMs, value };
          setCoverage(value);
        },
        () => undefined,
      );
    return () => {
      live = false;
    };
  }, [api, playable, cameraId, fromMs, coverageToMs]);
  const heldCoverage = useCallback(() => loaded.current, []);

  // The moment asked for: where the window says playback begins (an event's lead-in, else the
  // window's start), then wherever the player is sent. Home and the bar's start stay the window's.
  const [at, setAt] = useState<number | null>(clip.startMs ?? fromMs);
  const { view, videoRef, holdFirstPicture } = usePlayback({
    device,
    at: playable ? at : null,
    wanted,
    coverage: heldCoverage,
    clock,
    onAddress: setAt,
  });
  // A change of source (a drag of the handle, a seek outside the buffer, a quality) keeps the
  // last frame on screen until the new source has one: never the video's empty background.
  const holdCanvas = useRef<HTMLCanvasElement>(null);
  // The item before left its last frame: it stays over this one until this one has a picture
  // (before the first player is made, which lets it go with its own first picture).
  const carried = useRef(false);
  useLayoutEffect(() => {
    const canvas = holdCanvas.current;
    const video = videoRef.current;
    const kept = keptFrameRef.current;
    // Another camera: its first frame (or the empty picture) shows, never this one's last.
    if (
      canvas !== null &&
      kept !== null &&
      kept.cameraId === cameraId &&
      copyFrame(kept.canvas, canvas)
    ) {
      canvas.dataset.held = '';
      carried.current = true;
      holdFirstPicture();
    }
    // Leaving (another item, or the frame closed): the picture on screen is kept for the next.
    return () => {
      const shown =
        canvas?.hasAttribute('data-held') === true
          ? canvas
          : video !== null && video.readyState >= 2
            ? video
            : null;
      // Nothing on screen (no footage, a recording that cannot play): no older frame is kept,
      // which would be a picture of an event two items back.
      if (shown === null) {
        keptFrameRef.current = null;
        return;
      }
      const copy = keptFrameRef.current?.canvas ?? document.createElement('canvas');
      keptFrameRef.current = copyFrame(shown, copy) ? { cameraId, canvas: copy } : null;
    };
  }, [cameraId, holdFirstPicture, keptFrameRef, videoRef]);
  usePictureHold(holdCanvas, view.pictureHold, videoRef, playable);
  // The one-camera view's digital zoom (useStageZoom): the wheel or a pinch zooms at the pointer, a
  // drag pans the zoomed picture (and never seeks), a double-click or double-tap goes back to 1×,
  // and its keys work while the picture has the focus. The scrub bar and the row stay unzoomed.
  const {
    store: zoom,
    picture,
    layer,
  } = useStageZoom(
    playable,
    NO_CENTERING,
    () => {
      const video = videoRef.current;
      return video && video.videoWidth > 0 && video.videoHeight > 0
        ? { width: video.videoWidth, height: video.videoHeight }
        : null;
    },
    'contain',
  );
  const masks = usePrivacyMasks(cameraId);
  // Kept for the next item of this camera; written before the old picture's zoom is let go (a
  // layout effect's cleanup runs before the hook's, which puts it back to 1×).
  useLayoutEffect(
    () =>
      zoom.onChange(() => {
        keptZoomRef.current = { cameraId, view: zoom.get() };
      }),
    [zoom, cameraId, keptZoomRef],
  );
  // The next item of the same camera opens zoomed as the last was; another camera at 1×.
  useEffect(() => {
    const kept = keptZoomRef.current;
    if (kept !== null && kept.cameraId === cameraId) {
      zoom.restore(kept.view);
    } else {
      keptZoomRef.current = null;
      zoom.reset();
    }
  }, [zoom, cameraId, keptZoomRef]);
  // The level, said as the one-camera view says it.
  const [zoomWords, setZoomWords] = useState<string | null>(null);
  // The recorded sound, with Playback's speaker: muted until pressed, and a muted player fetches no audio.
  const sound = useRecordedSound({
    deviceId: playable ? cameraId : null,
    heard: view.audio,
    setSound: view.setSound,
    videoRef,
  });
  const timeMs = useTime(view.time) ?? at ?? fromMs;
  const [dragMs, setDragMs] = useState<number | null>(null);

  // The speed the browser remembers for clips.
  const [speed, setSpeedState] = useState(readClipSpeed);
  const speedSet = useRef(false);
  useEffect(() => {
    if (speedSet.current || !playable) return;
    speedSet.current = true;
    if (speed !== 1) view.setSpeed(speed as PlaybackSpeed);
  });

  const download = useClipDownload();
  const reason = whyNoPlay(access);
  const state = view.state;
  const paused = view.paused;
  // A recording this browser cannot play, or that failed, has nothing to pause or step through.
  const dead = state === 'unsupported' || state === 'failed';
  const controls = playable && !dead;
  // The box is still to answer (another item, a moment outside the buffer, a quality): the last
  // frame stays, with the busy spinner over it past --motion-busy-delay. Never a loading line.
  const waiting = controls && WAITING_STATES.has(state);
  const pictureBusy = usePictureBusy(waiting);
  // The item before's frame goes when this one has nothing to show in its place.
  useEffect(() => {
    if (carried.current && (dead || state === 'nothing')) view.pictureHold.set(false, true);
    if (state === 'playing' || state === 'paused') carried.current = false;
  }, [dead, state, view.pictureHold]);
  // While the box is away a failed recording says so calmly (the bar at the top says the rest),
  // and plays again from where it was as soon as the box answers.
  const { t: tCore } = useTranslation('core');
  const { reachable } = useConnectionState();
  useReconnected(() => {
    if (view.state === 'failed') view.seek(timeMs);
  });
  const stateWords =
    state === 'unsupported'
      ? (view.detail ?? 'This browser cannot play this recording.')
      : state === 'failed' && !reachable
        ? tCore('connection.unreachable')
        : state === 'failed'
          ? (view.detail ?? tCore('player.failed'))
          : (STATE_WORDS[state] ?? '');
  const shownMs = dragMs ?? timeMs;

  // A replay from the clip's end, until it is seen playing: the seek puts the time at its start,
  // and the first time past that start inside the clip is the replay's own. Until then a late
  // time from the old end is not the replay reaching the end.
  const [replayFrom, setReplayFrom] = useState<number | null>(null);
  if (replayFrom !== null && timeMs > replayFrom && timeMs < clip.toMs) setReplayFrom(null);

  const seek = (ms: number) => {
    setDragMs(null);
    setReplayFrom(null);
    view.seek(ms);
  };
  // The clip's end: the recording goes on past it, the clip does not.
  // Playing, the picture pauses there (a tick past it at most; the readout never shows more than
  // the length); Play there plays the clip again from where it began. A window still growing
  // (an event going on, or inside its post-roll) has no end yet.
  const atEnd = controls && !grows && dragMs === null && replayFrom === null && timeMs >= clip.toMs;
  const stopAtEnd = useEffectEvent(() => {
    view.pause();
  });
  useEffect(() => {
    if (atEnd && !paused) stopAtEnd();
  }, [atEnd, paused]);
  const playOrPause = () => {
    if (atEnd && paused) {
      const startMs = clip.startMs ?? clip.fromMs;
      setReplayFrom(startMs);
      view.jump(startMs);
    } else view.togglePause();
  };
  const stepFrame = (direction: -1 | 1) => {
    if (!controls) return;
    view.stepFrame(direction < 0 ? 'back' : 'forward');
  };
  const setSpeed = (value: number) => {
    setSpeedState(value);
    writeClipSpeed(value);
    view.setSpeed(value as PlaybackSpeed);
  };
  const { t } = useTranslation();
  /** What the wheel over the speed left it on, said once it rests. */
  const [wheelWords, setWheelWords] = useState<string | null>(null);
  const sayWheel = useSettledSay(setWheelWords);
  const wheelSpeed = (direction: 1 | -1) => {
    const next = nextSpeed(speed, direction, CLIP_SPEEDS);
    if (next === speed) return;
    setSpeed(next);
    sayWheel(t('playerWheel.clipSpeed', { speed: speedText(next) }));
  };
  const setQuality = (role: StreamRole) => {
    if (cameraId !== null) rememberRecordedChoice(cameraId, role);
    setWanted(role);
    view.changeRole(role);
  };

  // The server makes a clip of at most 30 minutes; a longer span belongs in a case.
  const tooLong = clip.toMs - clip.fromMs > MAX_CLIP_MS;
  const mayDownload = playable && has('playbackDownload') && !tooLong;
  const busy = download.state.kind === 'busy';
  const downloadTitle = !playable
    ? (reason ?? 'There is no footage to download.')
    : !has('playbackDownload')
      ? 'You may not download footage of this camera.'
      : tooLong
        ? tooLongWords
        : 'Download the clip as MP4';
  const startDownload = () => {
    if (!mayDownload || busy) return;
    download.start({
      cameraId,
      fromMs: clip.fromMs,
      toMs: clip.toMs,
      ...(downloadStream === undefined ? {} : { stream: downloadStream }),
    });
  };

  const { onPrevious, onNext } = neighbours;
  const onKeyDown = (keyEvent: KeyboardEvent) => {
    if (typing(keyEvent) || keyEvent.ctrlKey || keyEvent.metaKey || keyEvent.altKey) return;
    const target = keyEvent.target as HTMLElement;
    // Space presses a focused button or link itself; elsewhere (the bar, the picture) it plays.
    const pressable = target.closest('button, a') !== null;
    const actions: Record<string, () => void> = {
      ...(pressable || !controls
        ? {}
        : {
            ' ': playOrPause,
          }),
      // The start of the clip, from anywhere in the player (the bar's own Home does the same).
      ...(playable && target.getAttribute('role') !== 'slider'
        ? {
            Home: () => {
              seek(clip.fromMs);
            },
          }
        : {}),
      ',': () => {
        stepFrame(-1);
      },
      '.': () => {
        stepFrame(1);
      },
      '[': () => {
        onPrevious?.();
      },
      ']': () => {
        onNext?.();
      },
    };
    const action = actions[keyEvent.key];
    if (!action) return;
    keyEvent.preventDefault();
    action();
  };
  // The keys are the player's while focus is anywhere in it; the handler is read fresh each time.
  const root = useRef<HTMLDivElement>(null);
  const keys = useRef(onKeyDown);
  useEffect(() => {
    keys.current = onKeyDown;
  });
  useEffect(() => {
    // The header's buttons are the player's too, though drawn in the frame's title bar.
    const elements = [root.current, header].filter((element) => element !== null);
    const listen = (keyEvent: KeyboardEvent) => {
      keys.current(keyEvent);
    };
    for (const element of elements) element.addEventListener('keydown', listen);
    return () => {
      for (const element of elements) element.removeEventListener('keydown', listen);
    };
  }, [header]);

  const timelineHref = cameraId === null ? null : liveHref(cameraId, Math.round(shownMs));
  const shownRole = view.role;
  const otherRole: StreamRole = shownRole === 'main' ? 'sub' : 'main';
  const twoQualities = roles.includes('main') && roles.includes('sub');

  return (
    <div className={styles.player} ref={root}>
      {facts !== undefined && <p className={styles.playerFacts}>{facts}</p>}
      {playable ? (
        <div className={styles.playerPicture}>
          {/* The picture region takes the zoom (wheel, touch, keys); the box in it carries the transform. */}
          <div
            ref={picture}
            className={styles.playerZoom}
            data-zoomable=""
            // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- the picture takes the zoom's keys, as the one-camera view's does
            tabIndex={0}
            role="group"
            aria-label={pictureLabel(title)}
            aria-busy={pictureBusy.busy || undefined}
          >
            <div ref={layer} className={styles.playerZoomLayer}>
              <video
                ref={videoRef}
                className={styles.playerVideo}
                aria-label={`Recording of ${title}`}
                muted
                playsInline
                disableRemotePlayback
              />
              {/* The last frame, held while the player changes source (a drag, a seek, a quality). */}
              <canvas
                ref={holdCanvas}
                className={styles.playerHold}
                data-testid="picture-hold"
                aria-hidden="true"
              />
              {/* Last: the camera's privacy masks over every picture, moved by the zoom with them. */}
              <PrivacyMaskLayer masks={masks} place={(point) => zoom.boxAt(point)} />
            </div>
          </div>
          {pictureBusy.mark}
          <ZoomBadge store={zoom} name={title} lowQuality={false} />
          {view.filling && (
            <span
              className={styles.playerFill}
              role="img"
              aria-label={FILL_WORDS}
              title={FILL_WORDS}
            >
              LQ
            </span>
          )}
        </div>
      ) : (
        <div className={styles.playerNone} />
      )}
      {/* The bar works even where this browser cannot play: it still picks the moment the timeline opens at. */}
      {playable && (
        <div className={styles.playerScrubRow}>
          <ScrubBar
            clip={clip}
            // Never past the clip's end, as the time beside it: the slider's value and its words too.
            valueMs={Math.min(shownMs, clip.toMs)}
            // Holes only where the coverage was asked: what the window grew by since is being recorded.
            holes={holesIn(
              { fromMs: clip.fromMs, toMs: Math.min(clip.toMs, coverageToMs) },
              coverage === null ? null : footageOf(coverage),
            )}
            onPreview={(ms) => {
              setDragMs(ms);
              view.preview(ms);
            }}
            onSeek={seek}
          />
          {/* Elapsed / length; the clock is the bar's tip on a hover or a drag, and the details'. */}
          <span className={styles.playerTime}>
            {`${clipTimeText(clipPositionMs(clip, shownMs))} / ${clipTimeText(Math.round((clip.toMs - clip.fromMs) / 1000) * 1000)}`}
          </span>
        </div>
      )}
      {!playable && <p className={styles.message}>{reason}</p>}
      {/* One row: playing on the left, sound and quality on the right (components.md › Player controls). */}
      <div className={styles.playerBar} role="toolbar" aria-label="Player">
        <div className={styles.playerGroup}>
          {/* A playback toggle always answers: a wait shows over the picture, never here. */}
          <Button
            variant="primary"
            icon
            className={`${styles.playerButton} ${styles.playerPlay}`}
            disabled={!controls}
            aria-label={controls && !paused ? 'Pause' : 'Play'}
            title={controls && !paused ? 'Pause (Space)' : 'Play (Space)'}
            onClick={playOrPause}
          >
            <Icon icon={controls && !paused ? Pause : Play} />
          </Button>
          <button
            type="button"
            className={styles.playerButton}
            disabled={!controls}
            aria-label="Previous frame"
            title="Previous frame (,)"
            onClick={() => {
              stepFrame(-1);
            }}
          >
            <Icon icon={StepBack} />
          </button>
          <button
            type="button"
            className={styles.playerButton}
            disabled={!controls}
            aria-label="Next frame"
            title="Next frame (.)"
            onClick={() => {
              stepFrame(1);
            }}
          >
            <Icon icon={StepForward} />
          </button>
          <StageMenuButton
            className={styles.playerButton}
            label={`Playback speed, ${speedText(speed)}`}
            title={`Playback speed ${speedText(speed)}`}
            menuLabel="Playback speed"
            options={CLIP_SPEEDS.map((each) => ({ value: String(each), label: speedText(each) }))}
            value={String(speed)}
            pressOpens
            longPress={false}
            alignToRoom
            disabled={!controls}
            onChoose={(picked) => {
              setSpeed(Number(picked));
            }}
            onWheelStep={wheelSpeed}
          >
            {speedText(speed)}
          </StageMenuButton>
        </div>
        <div className={styles.playerGroup}>
          {/* None where the footage has no sound; with a mouse, its volume on a hover. */}
          {controls && (
            <SpeakerButton
              sound={sound.tileAudio.sound}
              reason={sound.tileAudio.reason}
              onToggle={sound.tileAudio.toggle}
              size="bar"
              volume={{ value: sound.volume, onChange: setVolume }}
            />
          )}
          {playable && twoQualities && (
            <button
              type="button"
              className={`${styles.playerButton} ${styles.playerChip}`}
              aria-label={`Picture quality ${QUALITY_SHORT[shownRole]}, switch to ${QUALITY_SHORT[otherRole]}`}
              title={`${QUALITY_WORDS[shownRole]}. Switch to ${QUALITY_SHORT[otherRole]}`}
              onClick={() => {
                setQuality(otherRole);
              }}
            >
              <span className={styles.playerChipFace}>{QUALITY_SHORT[shownRole]}</span>
            </button>
          )}
        </div>
      </div>
      {playable && (
        <>
          {/* Not shown (the badge is the level, the wheel and a pinch zoom), kept for what it says. */}
          <span hidden>
            <ZoomControl name={title} store={zoom} announce={setZoomWords} />
          </span>
          <Status className="sr-only">{zoomWords}</Status>
          <Status className="sr-only">{wheelWords}</Status>
        </>
      )}
      {playable && (
        <Status className={styles.message}>
          {`${stateWords}${view.note === null ? '' : ` ${view.note}`}`.trim() || null}
        </Status>
      )}
      {header !== null &&
        createPortal(
          <>
            {/* A disabled button gets no hover: the tooltip sits on its wrapper. */}
            <span className={styles.playerTip} title={downloadTitle}>
              <button
                type="button"
                className={styles.playerButton}
                data-trap-skip=""
                disabled={!mayDownload}
                aria-label="Download clip"
                aria-busy={busy || undefined}
                onClick={startDownload}
              >
                <Icon
                  icon={busy ? LoaderCircle : Download}
                  className={busy ? styles.spinning : undefined}
                />
              </button>
            </span>
            {/* The clip as the download takes it, into a case. */}
            {playable && addsToCase && (
              <AddToCaseButton
                cameraId={cameraId}
                cameraName={title}
                playheadMs={shownMs}
                stream={shownRole}
                range={{ startMs: clip.fromMs, endMs: clip.toMs }}
                {...(eventId === null ? {} : { eventId })}
                className={styles.playerButton}
              />
            )}
            {/* The event the clip came from: its details and Find similar. */}
            {opensEvent && eventId !== null && (
              <a
                className={styles.playerButton}
                data-trap-skip=""
                href={eventHref(eventId)}
                aria-label={tCore('player.openEvent')}
                title={tCore('player.openEventTip')}
              >
                <Icon icon={ListVideo} />
              </a>
            )}
            {playable && timelineHref !== null && (
              <a
                className={styles.playerButton}
                data-trap-skip=""
                href={timelineHref}
                aria-label="Open in timeline"
                title="Open in the full timeline here"
              >
                <Icon icon={SquareArrowOutUpRight} />
              </a>
            )}
          </>,
          header,
        )}
      <Status className={styles.message}>{downloadNote(download.state)}</Status>
      {access === 'live-only' && cameraId !== null && (
        <div className={styles.playerLinks}>
          <a className={styles.playerLink} href={liveHref(cameraId)}>
            Go to live
          </a>
        </div>
      )}
    </div>
  );
}
