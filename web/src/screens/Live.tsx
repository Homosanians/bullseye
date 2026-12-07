import { onPrivacyMasksChanged } from '../video/privacyMasks';
import {
  useCallback,
  useEffectEvent,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type CSSProperties,
  type ReactNode,
} from 'react';
import { Camera, Minimize } from 'lucide-react';
import { useApi } from '../api/context';
import { useTranslation } from 'react-i18next';
import { ErrorBlock } from '../components/ErrorBlock';
import { TitleCount } from '../components/TitleCount';
import { sessionLost } from '../api/sessionLost';
import type { DeletedCamera, Device, StreamRole } from '../api/types';
import { Button } from '../components/Button';
import { EmptyState } from '../components/EmptyState';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import {
  PHONE_LANDSCAPE_QUERY,
  PHONE_UPRIGHT_QUERY,
  STACKED_QUERY,
  THUMBS_BOTTOM_QUERY,
} from '../breakpoints';
import { useMediaQuery } from '../components/useMediaQuery';
import { LiveGridContext, type LiveGridShared } from '../video/context';
import { ConnectionSlots, PreparedOne, sharedSessionCheck } from '../video/liveGrid';
import { navigate, parseRoute } from '../navigation';
import type { ScreenProps } from './areas';
import { describeError } from './errors';
import { LoadFailure } from '../components/LoadFailure';
import { focusIsFree } from './focusFree';
import { rememberCamera } from './lastCamera';
import { atIn, calibrateIn, liveHref, openedIn, withSettings } from './liveAddress';
import { defaultMoment } from './Recordings';
import { DeletedCamerasGroup, deletedDevice } from './live/DeletedCameras';
import { usePermissions } from '../api/permissions';
import { preparesMain, streamFor, useLiveSettings } from './liveQuality';
import { LiveTile } from './LiveTile';
import type { LoadedCoverage } from './nextFootage';
import { footageAtIn } from './gridCoverage';
import { DRIFT_MS, SharedClock, TICK_MS } from './gridClock';
import { useThumbFootage } from './thumbFootage';
import { PlaybackControls } from './PlaybackControls';
import { PictureHold, TimeCell, usePlayback, type PlaybackView } from './playback';
import { recordedChoice, rememberRecordedChoice, wantedRecordedRole } from './recordedQuality';
import { FALLBACK_FRAME_MS, GRID_SPEEDS, nextSpeed } from './stepping';
import { useNeighbours } from './useNeighbours';
import { useIdle } from './useIdle';
import { useBoxSize, useWallFullscreen } from './useWallFullscreen';
import { isUnreachable } from './deviceLook';
import styles from './screens.module.css';
import { SystemCards } from './SystemCards';
import { DEFAULT_ZOOM } from './timeScale';
import { mergeSpans, qualitiesOf } from './scrollerTrack';
import { useRangeSelect } from './timeline/useRangeSelect';
import { ReplayEntryContext } from './replay/replayEntry';
import { useLiveReplay } from './replay/useLiveReplay';
import { TimeScroller } from './TimeScroller';
import { KeepRanking } from '../video/keepRanking';
import { ViewOptions } from './ViewOptions';
import { useNow } from './useNow';
import { useZoneClock } from './useZoneClock';
import {
  autoColumns,
  minTileWidth,
  pageColumns,
  gridScreens,
  type ColumnsChoice,
} from './live/layout';
import { useFitRoom } from './live/useFitRoom';
import { useScreenSteps } from './live/useScreenSteps';
import { GridTimelineDock } from './live/GridTimelineDock';
import { AlertTypeChips, PhoneAlerts, TODAY_TICK_MS, useTodayAlerts } from './live/PhoneAlerts';
import { filterIdOf, showOf } from '../feed/feedChoice';
import { useFilters } from '../filters/useFilters';
import { FeedPicker } from '../feed/FeedPicker';
import { conditionCount } from '../feed/feedRows';
import { useFeedMarks } from '../feed/useFeedMarks';
import { useFeedState } from '../feed/useFeedState';
import { PlayheadSlotContext, type PlayheadSlot } from './timeline/playheadSlot';
import { StageMenuSlotContext, type StageMenuSlot } from './timeline/stageMenuSlot';
import { useCameraSettings } from './live/LiveCameraSettings';
import { CameraSwipe } from './live/CameraDots';
import { CameraPicker } from './live/CameraPicker';
import { LiveHeader } from './live/LiveHeader';
import { liveLayout } from './live/phoneLayout';
import { timelineChoice, useLivePrefs } from './live/livePrefs';
import { tilesOnScreen, useGridScrub } from './live/gridScrub';
import { shortcutKey } from './shortcutKey';

export { liveHref, openedIn };

/** The list of cameras is read again this often while the tab shows, and whenever it is shown again. */
export const DEVICES_REFRESH_MS = 30_000;

/** A wall left alone this long hides the pointer and the overlays that show on a hover. */
export const WALL_IDLE_MS = 3000;

/** The gap between tiles of the grid: `--space-2`. */
const WALL_GAP_PX = 8;

/**
 * The width of the grid's own box, read in a layout effect as it mounts and on every resize, so
 * that the first frame already has its columns (a width of 0 would draw one, then jump).
 */
function useGridWidth(grid: { current: HTMLElement | null }, mounted: boolean): number | null {
  const [width, setWidth] = useState<number | null>(null);
  useLayoutEffect(() => {
    const target = grid.current;
    if (!mounted || !target) return undefined;
    const measure = () => {
      setWidth(target.clientWidth);
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return undefined;
    const observer = new ResizeObserver(measure);
    observer.observe(target);
    return () => {
      observer.disconnect();
    };
  }, [grid, mounted]);
  return width;
}

/**
 * The columns All cameras shows: the browser's choice, or Auto's number
 * of the viewport's width class, never more than the cameras, and never tiles under the minimum
 * in the grid's box. Before the box is measured (in a test without layout), the window stands in.
 */
export function gridColumns(input: {
  count: number;
  choice: ColumnsChoice;
  viewportWidth: number;
  gridWidth: number | null;
  landscapePhone: boolean;
  /** A phone held upright with the grid's standing scale: the cameras are a compact block. */
  phoneBlock?: boolean;
  gap: number;
}): number {
  const { gridWidth, viewportWidth, phoneBlock = false, ...rest } = input;
  // A phone held sideways shows two on Auto, as it always did, whatever its box: beside the rail,
  // the cards and the scroller it is narrow until L11 lays it out again. A phone held upright
  // shows two small tiles on Auto over the grid's standing scale.
  if ((rest.landscapePhone || phoneBlock) && rest.choice === 'auto') {
    return Math.max(1, Math.min(2, rest.count));
  }
  return autoColumns({
    ...rest,
    viewportWidth,
    gridWidth: gridWidth !== null && gridWidth > 0 ? gridWidth : viewportWidth,
  });
}

/** The window's width, for the Columns choice's width class and least tile. */
const windowWidth = () => window.innerWidth;
const onWindowResize = (onChange: () => void) => {
  window.addEventListener('resize', onChange);
  return () => {
    window.removeEventListener('resize', onChange);
  };
};

/** A seek that has not landed after this long is not waited for when another camera is picked. */
const PENDING_SEEK_MS = 5000;
/** The wall clock, read where a moment is compared with now (outside a render). */
const wallNow = () => Date.now();

/** A picture this near its target (either side) has landed. */
const SEEK_LANDED_MS = 1000;

const noQuality = () => undefined;
/** The grid in Playback holds no frame: it has no preview. */
const NO_HOLD = new PictureHold();
/** How long the grid's own scroll is put back while its rows settle after one camera or full screen. */
const SCROLL_BACK_MS = 1000;

/** Goes to another address of the app; the address is the router. */
function go(hash: string): void {
  window.location.hash = hash;
}

/** The nearest ancestor that scrolls: the screen area of the shell. */
function scrollerOf(element: Element | null): Element | null {
  for (let at = element?.parentElement ?? null; at !== null; at = at.parentElement) {
    const { overflowY } = getComputedStyle(at);
    if (overflowY === 'auto' || overflowY === 'scroll') return at;
  }
  return document.scrollingElement;
}

/** What scrolls the grid: the grid itself in whole rows too many for one screen, else its box. */
function gridScrollerOf(list: HTMLElement | null): Element | null {
  return list?.hasAttribute('data-scrolls') ? list : scrollerOf(list);
}

/**
 * Puts the grid's scroll back on the way back from one camera: on the grid itself where `own`
 * (whole rows too many for one screen), else on its box. Returns what to put back again while the
 * grid's rows settle, for the grid's own scroll; null otherwise.
 */
function scrollGridBack(
  list: HTMLElement | null,
  top: number,
  own: boolean,
): { top: number; until: number } | null {
  const scroller = own ? list : scrollerOf(list);
  if (scroller === null) return null;
  scroller.scrollTop = top;
  return own ? { top, until: performance.now() + SCROLL_BACK_MS } : null;
}

/**
 * What scrolls the wall: where the grid has a box of its own (a desktop), that box; elsewhere the
 * screen area, as `scrollerOf` finds it.
 */
function wallBoxOf(page: Element | null): Element | null {
  const own = page?.querySelector(':scope > [data-live-main]') ?? null;
  return own !== null && getComputedStyle(own).overflowY === 'auto' ? own : scrollerOf(page);
}

type Load =
  | { status: 'loading' }
  | { status: 'ready'; devices: Device[] }
  | { status: 'failed'; error: unknown };

/**
 * The live grid: every camera's sub stream, the main stream where a tile is switched to it.
 * Only tiles on screen play, and at most `MAX_LIVE_CONNECTIONS` of them at once. A column of
 * system cards sits beside it.
 *
 * `#/live/<id>` shows one camera large, on its main stream: the same tile, so its sub picture
 * stays on screen until main has taken over. The grid becomes the list of thumbnails beside it,
 * the same tiles again, so that a thumbnail picked there is shown large by the same hand-over;
 * then the time scroller, and the control bar under the picture. Back on the grid, the scroll
 * position and the focus are where they were.
 */
export function Live({ path = '' }: Partial<ScreenProps>) {
  const api = useApi();
  const { t } = useTranslation('core');
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);
  /** The streams the user chose, by device id. A tile without a choice plays the sub stream. */
  const [chosen, setChosen] = useState<Record<string, StreamRole>>({});
  const [announcement, setAnnouncement] = useState<string | null>(null);
  const opened = openedIn(path);
  // Without Playback the address's `?at=` is ignored: the view is live, with no scroller and no playback bar.
  const canPlay = usePermissions().has('playback');
  const pathAt = canPlay ? atIn(path) : null;
  /** The address asks for the PTZ calibration of the camera it opens (`?calibrate=ptz`). */
  const calibrating = opened !== null && calibrateIn(path);
  /**
   * The moment the view plays from, or null while it is live. It follows the address, and moves
   * a step ahead of it when this screen writes the address itself (the event comes after).
   */
  const [wantedAt, setAddressAt] = useState(pathAt);
  // A setter called from anywhere cannot bring Playback to a user who may not have it.
  const addressAt = canPlay ? wantedAt : null;
  const [seenPathAt, setSeenPathAt] = useState(pathAt);
  if (seenPathAt !== pathAt) {
    setSeenPathAt(pathAt);
    setAddressAt(pathAt);
  }
  /** True when this screen added the address of the Playback to the history: Back leads to live. */
  const playbackPushed = useRef(false);
  /** The target of the last seek written to the address, and when: until the picture lands on it. */
  const pendingSeek = useRef<{ at: number; stamp: number; fresh: boolean } | null>(null);
  /** The target of a seek the picture has not reached (`shown` is the time it still shows), else null. */
  const pendingTarget = useCallback((shown: number | null): number | null => {
    const seeking = pendingSeek.current;
    return seeking !== null &&
      Date.now() - seeking.stamp < PENDING_SEEK_MS &&
      (shown === null || Math.abs(shown - seeking.at) > SEEK_LANDED_MS)
      ? seeking.at
      : null;
  }, []);
  // The address changed from anywhere but a seek of this screen (Back, forward, a link): what
  // was waited for is no longer the viewer's place.
  useEffect(() => {
    if (pendingSeek.current !== null && pendingSeek.current.at !== pathAt) {
      pendingSeek.current = null;
    }
  }, [pathAt]);
  /** True once Playback was entered from live since the view was opened from the grid. */
  const playbackTouched = useRef(false);
  const grid = useRef<HTMLUListElement>(null);
  /** True when the view was opened from this grid, so that going back is the browser's Back. */
  const openedHere = useRef(false);
  /** Where the grid was scrolled when a camera was opened. */
  const scrolledTo = useRef<number | null>(null);
  /** True when that was the grid's own scroll (whole rows too many for one screen). */
  const scrolledOwn = useRef(false);
  /**
   * The grid's own scroll to put back, for a moment, as its rows settle on the way back from one
   * camera or full screen: the columns and the room come back a layout or two later, and a scroll
   * set in between would snap to another row.
   */
  const gridScrollBack = useRef<{ top: number; until: number } | null>(null);
  /** The camera opened from the grid, where the scroll position was kept. */
  const openedFrom = useRef<string | null>(null);
  /** The camera picked from the thumbnails, whose place in the list takes the focus. */
  const pickedHere = useRef<string | null>(null);
  /**
   * The camera the user last asked to see large, from the grid or the thumbnails: the tile
   * that takes the focus back on the grid. Not the camera last drawn large: a pick followed at
   * once by Escape or Back can come back to the grid before the pick was ever drawn.
   */
  const lastChosen = useRef<string | null>(null);
  /** The same, for the render: that camera's heading does not take the focus. */
  const [pickedId, setPickedId] = useState<string | null>(null);
  /** The LQ/HQ choice of the one-camera view, by device id. Without one, it shows main. */
  const [quality, setQuality] = useState<Record<string, StreamRole>>({});
  /** Tiles of the grid on main because they are zoomed: only while the tile holds its extra place. */
  const [zoomMain, setZoomMain] = useState<Record<string, boolean>>({});
  /** The LQ/HQ choice for recordings, apart from the live choice: Back to live keeps live's own. */
  const [recordedQuality, setRecordedQuality] = useState<Record<string, StreamRole>>({});
  /** The paused picture of the one-camera view: whose, and since when. Another camera plays. */
  const [paused, setPaused] = useState<{ id: string; at: number } | null>(null);
  /** The time scroller's zoom, kept while another camera is picked, and between the grid and the view. */
  const [zoom, setZoom] = useState(DEFAULT_ZOOM);
  /** A camera opened from the grid in Playback while its clock was paused: its picture opens paused. */
  const openPaused = useRef(false);
  /** The view was opened from the grid in Playback: leaving it goes back to the grid in Playback. */
  const fromGridPlayback = useRef(false);
  /**
   * Where the one-camera view in Playback was when last seen, and whether paused: the browser's
   * Back to the grid takes the grid there, as Escape does.
   */
  const leftAt = useRef<{ id: string; at: number; paused: boolean } | null>(null);
  const takePause = useCallback(() => {
    const paused = openPaused.current;
    openPaused.current = false;
    return paused;
  }, []);

  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setLoad({ status: 'ready', devices });
      },
      (error: unknown) => {
        if (current) setLoad({ status: 'failed', error });
      },
    );
    return () => {
      current = false;
    };
  }, [api, attempt]);

  // Cameras are added, renamed and go offline while this screen is open. A reading that fails
  // changes nothing: the tiles play on, and a lost session is told by the client itself.
  useEffect(() => {
    let current = true;
    const refresh = () => {
      if (document.visibilityState === 'hidden') return;
      api.listDevices().then(
        (devices) => {
          if (!current) return;
          setLoad((last) => (last.status === 'ready' ? { status: 'ready', devices } : last));
        },
        () => undefined,
      );
    };
    const timer = setInterval(refresh, DEVICES_REFRESH_MS);
    document.addEventListener('visibilitychange', refresh);
    // A privacy mask just drawn in a camera's panel is shown at once, not at the next reading.
    const masksChanged = onPrivacyMasksChanged(refresh);
    return () => {
      current = false;
      clearInterval(timer);
      document.removeEventListener('visibilitychange', refresh);
      masksChanged();
    };
  }, [api]);

  const shared = useMemo<LiveGridShared>(
    () => ({
      slots: new ConnectionSlots(),
      // A socket that was refused cannot say why. If the session is gone, the whole app must know.
      checkSession: sharedSessionCheck(async () => {
        const signedIn = (await api.getSession()).state === 'signedIn';
        if (!signedIn) sessionLost.raise();
        return signedIn;
      }),
      announce: setAnnouncement,
      prepared: new PreparedOne(),
      ranking: new KeepRanking(),
    }),
    [api],
  );

  // The deleted cameras whose footage is kept: Playback only, never live, PTZ or settings.
  const [deletedCameras, setDeletedCameras] = useState<DeletedCamera[]>([]);
  useEffect(() => {
    if (!canPlay) return;
    let current = true;
    api.listDeletedCameras().then(
      (found) => {
        if (current) setDeletedCameras(found);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, canPlay]);
  // A deleted camera opened by the address is shown as a camera of the list while it is open, in Playback only.
  const openedDeleted =
    opened === null ||
    load.status !== 'ready' ||
    load.devices.some((device) => device.id === opened)
      ? null
      : (deletedCameras.find((camera) => camera.cameraId === opened) ?? null);
  const devices = useMemo(
    () =>
      load.status !== 'ready'
        ? []
        : openedDeleted === null
          ? load.devices
          : [...load.devices, deletedDevice(openedDeleted)],
    [load, openedDeleted],
  );
  const deviceIds = useMemo(
    () => (load.status === 'ready' ? load.devices.map((device) => device.id) : []),
    [load],
  );
  const liveSettings = useLiveSettings(deviceIds);
  const openedDevice =
    opened === null ? null : (devices.find((device) => device.id === opened) ?? null);
  const unknown = opened !== null && load.status === 'ready' && openedDevice === null;
  const stagedId = openedDevice?.id ?? null;
  const page = useRef<HTMLDivElement>(null);
  const cameraNames = useMemo(
    () =>
      new Map(
        (load.status === 'ready' ? load.devices : []).map((device) => [device.id, device.name]),
      ),
    [load],
  );
  // The camera's settings over the view (admins), their tab in the address (`?settings=zones`).
  const cameraSettings = useCameraSettings({
    path,
    // A deleted camera has no settings left.
    device: openedDeleted === null ? openedDevice : null,
    names: cameraNames,
    page,
  });
  /** The open tab, for the address writes of Playback and live: the panel stays through them. */
  const panelTab = useRef(cameraSettings.tab);
  useEffect(() => {
    panelTab.current = cameraSettings.tab;
  });
  const stagedAt = stagedId === null ? null : addressAt;

  // The grid in Playback: `#/live?at=<ms>`. One shared clock drives every tile's
  // recorded player (gridClock.ts, gridTile.ts); the address is the moment last picked, never
  // the clock's ticks.
  const gridMode = opened === null && addressAt !== null;
  const gridAt = gridMode ? addressAt : null;
  const gridClock = useMemo(() => new SharedClock(), []);
  /** The clock's position a few times a second, for the scroller's marker and the control bar. */
  const gridPosition = useMemo(() => new TimeCell(), []);
  /** The same to the whole second, for the tiles' labels: they all say the same, and rarely change. */
  const gridLabel = useMemo(() => new TimeCell(), []);
  /** Back to live, as of the latest render: the clock calls it when it reaches now. */
  const goLiveRef = useRef<() => void>(() => undefined);
  const writeGridCells = useCallback(() => {
    gridClock.settle();
    const position = gridClock.position();
    gridPosition.set(Math.round(position));
    gridLabel.set(Math.floor(position / 1000) * 1000);
    // The clock has run into now (a fast rate, or a long watch): the grid is live again.
    if (gridClock.status === 'running' && position >= Date.now()) goLiveRef.current();
  }, [gridClock, gridPosition, gridLabel]);
  // A moment was picked (or the address was opened): the clock starts there before the tiles do.
  useLayoutEffect(() => {
    if (gridAt === null) return;
    gridClock.start(gridAt);
    writeGridCells();
  }, [gridAt, gridClock, writeGridCells]);
  useEffect(() => {
    if (!gridMode) return;
    const timer = setInterval(writeGridCells, TICK_MS);
    const unsubscribe = gridClock.subscribe(writeGridCells);
    return () => {
      clearInterval(timer);
      unsubscribe();
    };
  }, [gridMode, gridClock, writeGridCells]);
  const clockStatus = useSyncExternalStore(gridClock.subscribe, () => gridClock.status);
  const clockRate = useSyncExternalStore(gridClock.subscribe, () => gridClock.rate);
  /** The union of the cameras' coverage the scroller holds, and each camera's own inside it. */
  const [gridHeld, setGridHeld] = useState<LoadedCoverage | null>(null);
  const gridHeldRef = useRef(gridHeld);
  useEffect(() => {
    gridHeldRef.current = gridHeld;
  }, [gridHeld]);
  /**
   * Whether a camera has footage at a moment, from the coverage the scroller holds; null where
   * that does not say: the moment is outside what it holds, or so near now that footage
   * recorded since it was read is not in it.
   */
  const footageOfCamera = useCallback((deviceId: string, atMs: number): boolean | null => {
    if (atMs >= Date.now() - 2 * 60_000) return null;
    const own = gridHeldRef.current?.each?.find((each) => each.deviceId === deviceId);
    if (!own || atMs < own.fromMs || atMs >= own.toMs) return null;
    return footageAtIn(own.value, atMs);
  }, []);
  // The grid's timeline marks the Alerts of its cameras: View options (this browser's) turn them
  // off, or leave some cameras out.
  const [{ events: storedTimelineEvents, eventsHidden, gridTimeline, otherStrip }] = useLivePrefs();
  const timelineFilters = useFilters();
  const timelineEvents = timelineChoice(
    storedTimelineEvents,
    { has: (id) => timelineFilters.find(id) !== null },
    timelineFilters.loaded && !timelineFilters.failed,
  );
  const gridMarks = useMemo(() => {
    if (load.status !== 'ready' || timelineEvents === 'off') return null;
    const hidden = new Set(eventsHidden);
    return {
      show: showOf(timelineEvents),
      saved: filterIdOf(timelineEvents),
      cameraIds: load.devices.filter((device) => !hidden.has(device.id)).map((device) => device.id),
      nameOf: (cameraId: string) =>
        load.devices.find((device) => device.id === cameraId)?.name ?? cameraId,
    };
  }, [load, timelineEvents, eventsHidden]);
  // The phone's Alerts over the grid count every camera of the grid, whatever the timeline's marks.
  const alertCameraIds = useMemo(
    () => (load.status === 'ready' ? load.devices.map((device) => device.id) : []),
    [load],
  );
  const nameOfCamera = useCallback(
    (cameraId: string) =>
      (load.status === 'ready'
        ? load.devices.find((device) => device.id === cameraId)?.name
        : null) ?? cameraId,
    [load],
  );
  const timelineCameras = useMemo(
    () =>
      load.status === 'ready'
        ? load.devices.map((device) => ({ id: device.id, name: device.name }))
        : [],
    [load],
  );
  const gridCameras = useMemo(
    () =>
      load.status === 'ready'
        ? load.devices.map((device) => ({
            id: device.id,
            streams: device.streams.map((s) => s.role),
            mainRecorded: device.recordedStreams !== 'sub',
          }))
        : [],
    [load],
  );

  // Playback: the recorded player, driven by the address. The coverage the time scroller holds
  // is shared with it (the player's jumps over gaps) and with the control bar (HQ or not here).
  const clock = useZoneClock();
  const [held, setHeld] = useState<LoadedCoverage | null>(null);
  const heldRef = useRef(held);
  useEffect(() => {
    heldRef.current = held;
  }, [held]);
  const heldCoverage = useCallback(() => heldRef.current, []);
  const stagedRoles = openedDevice?.streams.map((stream) => stream.role) ?? [];
  // The choice is shared with the event and case clip player (recordedQuality.ts).
  const wantedRole: StreamRole = wantedRecordedRole(
    stagedId ?? '',
    stagedRoles,
    stagedId === null ? undefined : (recordedQuality[stagedId] ?? recordedChoice(stagedId)),
  );
  const { view: playback, videoRef: recordedRef } = usePlayback({
    device: openedDevice,
    at: stagedAt,
    wanted: wantedRole,
    coverage: heldCoverage,
    clock,
    takePause,
    // 32× and above walk keyframes in the one-camera view (the grid stops at 16×).
    keyframes: true,
    onAddress: (atMs) => {
      if (stagedId === null) return;
      const here = atIn(parseRoute(window.location.hash).path);
      setAddressAt(atMs);
      // `fresh`: the player sets its time to the target in the same call; that is not a landing.
      const made = { at: atMs, stamp: Date.now(), fresh: true };
      pendingSeek.current = made;
      queueMicrotask(() => {
        made.fresh = false;
      });
      setPaused(null);
      if (here === null) {
        // From live: a new step in the history, so that Back comes back to live.
        playbackPushed.current = true;
        playbackTouched.current = true;
        setAnnouncement(`${openedDevice?.name ?? stagedId}: playback.`);
        go(withSettings(liveHref(stagedId, atMs), panelTab.current));
      } else {
        window.location.replace(withSettings(liveHref(stagedId, atMs), panelTab.current));
      }
    },
  });
  // The picture lands on the target of a seek: from then on the picture's own time is the place.
  useEffect(() => {
    const time = playback.time;
    return time.subscribe(() => {
      const seeking = pendingSeek.current;
      if (
        seeking !== null &&
        !seeking.fresh &&
        time.value !== null &&
        Math.abs(time.value - seeking.at) <= SEEK_LANDED_MS
      ) {
        pendingSeek.current = null;
      }
    });
  }, [playback.time]);
  // Where the view in Playback is, kept for the way back to the grid (the picture's time is gone
  // by the time the grid is drawn).
  useEffect(() => {
    if (stagedId === null || addressAt === null) {
      if (stagedId !== null) leftAt.current = null;
      return;
    }
    const time = playback.time;
    const paused = playback.paused;
    const keep = () => {
      const at = pendingTarget(time.value) ?? time.value ?? addressAt;
      leftAt.current = { id: stagedId, at: Math.round(at), paused };
    };
    keep();
    return time.subscribe(keep);
  }, [playback.time, stagedId, addressAt, pendingTarget, playback.paused]);
  const neighbours = useNeighbours({
    time: playback.time,
    fallbackAt: addressAt,
    coverage: held,
    deviceId: stagedId,
    roles: stagedRoles,
    active: addressAt !== null,
  });
  // The clip range of the one-camera view in Playback: its scale and its control bar share it.
  const clipFootage = useCallback(() => {
    const coverage = heldRef.current;
    if (coverage === null || coverage.deviceId !== stagedId) return [];
    const q = qualitiesOf(coverage.value, stagedRoles);
    return mergeSpans([...q.main, ...q.sub]);
    // `stagedRoles` is read again with `stagedId`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [stagedId, gridClock]);
  // An analysis replay of the camera shown large, in Playback (administrators): its panel takes
  // the camera settings' place beside the picture, its overlay lies over the picture.
  const replay = useLiveReplay({
    device: openedDevice,
    playing: addressAt !== null,
    playback,
    clock,
    page,
    settingsOpen: cameraSettings.tab !== null,
    closeSettings: cameraSettings.requestClose,
  });
  const clipRange = useRangeSelect({
    playback: stagedId !== null && addressAt !== null ? playback : null,
    deviceId: stagedId,
    zoom,
    setZoom,
    footage: clipFootage,
  });
  useEffect(() => {
    if (addressAt === null) playbackPushed.current = false;
  }, [addressAt]);
  useEffect(() => {
    if (stagedId !== null) rememberCamera(stagedId);
  }, [stagedId, gridClock]);
  // Back in the grid from a camera walked at 32× or more: the grid plays at most at 16×.
  useEffect(() => {
    if (stagedId === null && !GRID_SPEEDS.includes(gridClock.rate)) {
      gridClock.setRate(nextSpeed(gridClock.rate, 1, GRID_SPEEDS));
    }
  }, [stagedId, gridClock]);

  // The thumbnails beside the large view in Playback: each plays its own camera's
  // recording at the moment of the large picture, on the same shared clock as the grid, which
  // here follows the large view (its picture time, pause and speed) instead of leading.
  const followAt = stagedId !== null && liveSettings.follow ? addressAt : null;
  const followThumbs = followAt !== null;
  const thumbFootage = useThumbFootage(
    deviceIds.filter((id) => id !== stagedId),
    followAt,
    followThumbs,
  );
  const playbackNow = useRef(playback);
  useEffect(() => {
    playbackNow.current = playback;
  });
  // A moment was picked (or another camera was): the thumbnails start there before the tiles do.
  useLayoutEffect(() => {
    if (followAt === null) return;
    gridClock.start(followAt);
    gridLabel.set(Math.floor(followAt / 1000) * 1000);
  }, [followAt, stagedId, gridClock, gridLabel]);
  const syncThumbs = useCallback(() => {
    const view = playbackNow.current;
    gridClock.settle();
    // A seek the picture has not reached: it still shows the time from before, which is not where
    // the viewer is. The clock stands at the target (start) until the picture lands.
    const shown = pendingTarget(view.time.value) === null ? view.time.value : null;
    if (view.paused) {
      if (!gridClock.paused) {
        gridClock.pause();
        if (shown !== null) gridClock.retime(shown);
      }
    } else {
      gridClock.resume();
    }
    if (gridClock.rate !== view.speed) gridClock.setRate(view.speed);
    if (view.state === 'playing' && shown !== null) {
      if (gridClock.status === 'pending') gridClock.anchor(shown);
      else if (
        gridClock.status === 'running' &&
        Math.abs(gridClock.position() - shown) > DRIFT_MS * Math.max(1, gridClock.rate)
      ) {
        gridClock.retime(shown);
      }
    }
    gridLabel.set(Math.floor(gridClock.position() / 1000) * 1000);
  }, [gridClock, gridLabel, pendingTarget]);
  useEffect(() => {
    if (!followThumbs) return;
    syncThumbs();
    const timer = setInterval(syncThumbs, TICK_MS);
    return () => {
      clearInterval(timer);
    };
  }, [followThumbs, syncThumbs, playback.paused, playback.speed, playback.state]);

  /** Back to live: through the live start of the tile, with the history as it was before. */
  const goLive = () => {
    // A deleted camera has no live: its view stays in Playback.
    if (openedDeleted !== null) return;
    setPaused(null);
    pendingSeek.current = null;
    // A camera that is not on this box has nothing to go back to.
    if (addressAt === null || (opened !== null && stagedId === null)) return;
    setAddressAt(null);
    setAnnouncement(
      stagedId === null ? 'All cameras: live.' : `${openedDevice?.name ?? stagedId}: live.`,
    );
    if (playbackPushed.current) {
      playbackPushed.current = false;
      window.history.back();
    } else {
      window.location.replace(withSettings(liveHref(stagedId ?? undefined), panelTab.current));
    }
  };

  useEffect(() => {
    goLiveRef.current = goLive;
  });

  // A deleted camera opened without a moment opens in Playback, where its footage is: never live.
  const deletedId = openedDeleted?.cameraId ?? null;
  useEffect(() => {
    if (deletedId === null || addressAt !== null) return;
    let current = true;
    void defaultMoment(api, deletedId, Date.now()).then((at) => {
      if (current) window.location.replace(liveHref(deletedId, at));
    });
    return () => {
      current = false;
    };
  }, [api, deletedId, addressAt]);

  /**
   * The handle of the scroller is dragged from live: its first step plays that moment, which puts
   * the view in Playback (one step in the history, as any pick from live), and the steps after it
   * are previews as in Playback. A drag that is cancelled goes back to live.
   */
  const dragFromLive = useRef(false);
  const previewAt = (timeMs: number) => {
    if (addressAt === null && !dragFromLive.current) {
      dragFromLive.current = true;
      playback.seek(timeMs);
    } else {
      playback.preview(timeMs);
    }
  };
  const cancelPreviewAt = () => {
    if (dragFromLive.current) {
      dragFromLive.current = false;
      goLive();
    } else {
      playback.cancelPreview();
    }
  };

  /** The cameras whose tiles are on screen now: a scrub of the grid's handle asks for their pictures only. */
  const visibleTiles = () => {
    const figures = [...(grid.current?.querySelectorAll<HTMLElement>('figure[data-device]') ?? [])];
    return tilesOnScreen(
      figures.flatMap((figure) =>
        figure.dataset.device
          ? [{ id: figure.dataset.device, box: figure.getBoundingClientRect() }]
          : [],
      ),
      { width: window.innerWidth, height: window.innerHeight },
      // The list's own box: on a phone the block of cameras scrolls inside it.
      grid.current?.getBoundingClientRect(),
    );
  };
  // While the grid's handle is dragged, each tile on screen shows its camera at the dragged
  // moment; a camera the grid's coverage says has no footage there is not asked.
  const scrub = useGridScrub(visibleTiles, footageOfCamera);
  // Back to live by any way (LIVE, L, the clock reaching now): no scrub stills over live tiles.
  const { cancel: cancelScrub } = scrub;
  useEffect(() => {
    if (!gridMode) cancelScrub();
  }, [gridMode, cancelScrub]);

  /** A moment was picked on the grid's scroller or by a step: every tile plays from there. */
  const pickGrid = (atMs: number) => {
    const target = Math.round(atMs);
    const here = atIn(parseRoute(window.location.hash).path);
    setAddressAt(target);
    if (here === null) {
      // From live: a new step in the history, so that Back comes back to live.
      playbackPushed.current = true;
      playbackTouched.current = true;
      setAnnouncement('All cameras: playback.');
      go(liveHref(undefined, target));
    } else {
      window.location.replace(liveHref(undefined, target));
    }
  };

  /** The grid's playback as the control bar sees it: the shared clock's pause, speed and steps. */
  const gridView: PlaybackView = {
    time: gridPosition,
    // The grid has no preview: it would be a seek of every tile at every step of a drag.
    previewing: null,
    pictureHold: NO_HOLD,
    preview: () => undefined,
    cancelPreview: () => undefined,
    state: clockStatus === 'pending' ? 'loading' : clockStatus === 'paused' ? 'paused' : 'playing',
    role: 'sub',
    filling: false,
    paused: clockStatus === 'paused',
    speed: clockRate,
    note: null,
    seek: pickGrid,
    jump: pickGrid,
    togglePause: () => {
      if (gridClock.paused) gridClock.resume();
      else gridClock.pause();
    },
    pause: () => {
      gridClock.pause();
    },
    step: (deltaMs) => {
      const target = gridClock.position() + deltaMs;
      if (target >= wallNow()) goLive();
      else pickGrid(target);
    },
    stepFrame: (direction) => {
      // A frame is looked at, not played through. The cameras' frames are not the same length
      // or on the same instants: this is the shortest step, not a frame of every tile.
      gridClock.pause();
      pickGrid(gridClock.position() + (direction === 'back' ? -1 : 1) * FALLBACK_FRAME_MS);
    },
    frameMs: () => FALLBACK_FRAME_MS,
    setSpeed: (speed) => {
      gridClock.setRate(speed);
    },
    // Every tile plays the low quality stream; there is no choice to make.
    changeRole: () => undefined,
  };

  /** The moment the one-camera view in Playback is at (a seek on its way counts), or null while live. */
  const leavingMoment = (): number | null =>
    stagedId === null || addressAt === null
      ? null
      : Math.round(pendingTarget(playback.time.value) ?? playback.time.value ?? addressAt);

  /**
   * The camera large: on the grid in Playback at the clock's moment, or at `atMs` (a mark of the
   * grid's timeline: the camera at its event, from live too).
   */
  const open = (device: Device, atMs?: number) => {
    const scroller = gridScrollerOf(grid.current);
    scrolledTo.current = scroller?.scrollTop ?? null;
    scrolledOwn.current = scroller !== null && scroller === grid.current;
    openedFrom.current = device.id;
    lastChosen.current = device.id;
    pickedHere.current = null;
    openedHere.current = true;
    playbackTouched.current = false;
    setPickedId(null);
    // On the grid in Playback the camera opens in Playback at the clock's moment, on main (the
    // one-camera view's own choice of stream), paused if the grid was.
    openPaused.current = atMs === undefined && gridMode && gridClock.paused;
    fromGridPlayback.current = gridMode;
    go(
      atMs !== undefined
        ? liveHref(device.id, atMs)
        : gridMode
          ? liveHref(device.id, gridClock.position())
          : liveHref(device.id),
    );
  };
  /** A mark of the grid's timeline (or its picture): that camera at the event. */
  const openAtEvent = (cameraId: string, atMs: number) => {
    const device = devices.find((one) => one.id === cameraId);
    if (device) open(device, atMs);
  };
  /** Another camera large, from the thumbnails: the same step back to the grid as before. */
  const pickThumbnail = (device: Device) => {
    pickedHere.current = device.id;
    lastChosen.current = device.id;
    setPickedId(device.id);
    if (addressAt === null || stagedId === null) {
      window.location.replace(liveHref(device.id));
      return;
    }
    // In Playback another camera opens at the same moment, paused or playing as the
    // picture was, in a step of its own in the history so that Back returns to the camera left
    // at its moment. The step back to live is no longer the browser's Back: it is a new address.
    // A seek that has not landed yet (the picture has not reached its target) is where the
    // viewer is: its target, not the time the picture still shows.
    const moment = Math.round(
      pendingTarget(playback.time.value) ?? playback.time.value ?? addressAt,
    );
    playbackPushed.current = false;
    playbackTouched.current = true;
    setPaused(null);
    pendingSeek.current = null;
    // The camera left keeps the moment it had reached in its own entry (no event: the screen is
    // not to seek again), so that Back comes to it there.
    window.history.replaceState(
      window.history.state,
      '',
      withSettings(liveHref(stagedId, moment), panelTab.current),
    );
    go(liveHref(device.id, moment));
  };
  const close = () => {
    setPickedId(null);
    const moment = leavingMoment();
    const fromGrid = fromGridPlayback.current;
    fromGridPlayback.current = false;
    if (moment !== null && stagedId !== null && fromGrid) {
      // In Playback the grid opens at the moment the view had reached, paused or playing as the
      // picture was. The entry behind is the grid at the moment it was left: the browser's Back
      // goes to it (one entry per opening, the history does not grow), and arriving there puts
      // the grid at the moment reached (see `leftAt` where the view closes).
      leftAt.current = { id: stagedId, at: moment, paused: playback.paused };
      if (openedHere.current && !playbackTouched.current) {
        openedHere.current = false;
        window.history.back();
        return;
      }
      // A camera picked from the thumbnails since added entries: going back by a count could
      // land anywhere. The grid is a new step, and the camera's entry keeps its moment.
      openedHere.current = false;
      leftAt.current = null;
      // The step back from the grid is now the camera, not live: Back to live is a new address.
      playbackPushed.current = false;
      if (playback.paused) gridClock.pause();
      else gridClock.resume();
      window.history.replaceState(
        window.history.state,
        '',
        withSettings(liveHref(stagedId, moment), panelTab.current),
      );
      go(liveHref(undefined, moment));
      return;
    }
    if (openedHere.current && !playbackTouched.current) {
      openedHere.current = false;
      window.history.back();
    } else {
      // A Playback entered from live added entries to the history, and a camera picked since
      // can have left some of them below the one on screen: going back by a count could land
      // anywhere. The grid is a new step instead, and Back from it returns to the view.
      openedHere.current = false;
      go(liveHref());
    }
  };

  // Escape leaves the one-camera view, wherever the focus is in it.
  useEffect(() => {
    if (stagedId === null) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && !event.defaultPrevented) {
        event.preventDefault();
        // The camera's panel or the replay's is the innermost layer: Escape closes it first.
        if (cameraSettings.tab !== null) cameraSettings.requestClose();
        else if (replay.open) replay.close();
        else close();
      }
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
    };
  });

  // Said once when the view opens and once when it closes.
  const [announced, setAnnounced] = useState<string | null>(null);
  if (announced !== stagedId) {
    setAnnounced(stagedId);
    // A pause belongs to one showing of one camera: closing the view, or picking another
    // camera, plays again. Otherwise the camera opened again would come back paused, over a
    // picture whose held frame is gone.
    setPaused(null);
    if (stagedId !== null) {
      const roles = openedDevice?.streams.map((stream) => stream.role) ?? [];
      const shownRole = streamFor(
        liveSettings.qualityOf(stagedId),
        'stage',
        roles,
        quality[stagedId],
      );
      setAnnouncement(`${openedDevice?.name ?? stagedId}, shown large on the ${shownRole} stream.`);
    } else if (announced !== null) {
      setAnnouncement('All cameras.');
    }
  }

  // Back on the grid, the scroll position is where it was and the focus is on the tile that
  // was opened.
  const before = useRef<string | null>(null);
  useEffect(() => {
    const was = before.current;
    before.current = stagedId;
    // A camera reached by a link or the address (not opened from the grid here): leaving it is
    // not a way back to the grid in Playback.
    if (stagedId !== null && stagedId !== lastChosen.current) fromGridPlayback.current = false;
    if (stagedId !== null && pickedHere.current === stagedId) {
      // A thumbnail was picked: the focus stays in the list, on the camera now shown large.
      // Only while the focus is still where the pick left it: on the thumbnail that was
      // pressed (now the large picture) or nowhere, if that button went away. A user who has
      // gone on to another control keeps it.
      pickedHere.current = null;
      const marker = [
        ...(grid.current?.querySelectorAll<HTMLElement>('[data-current]') ?? []),
      ].find((item) => item.dataset.current === stagedId);
      if (focusIsFree(marker?.closest('li'))) marker?.focus({ preventScroll: true });
      return;
    }
    if (was === stagedId || stagedId !== null || was === null) return;
    // The browser's Back took us here: what opened the view is no longer a step back.
    openedHere.current = false;
    fromGridPlayback.current = false;
    // Back from the view in Playback to the grid in Playback: the grid goes on from where the
    // view was (its entry says the moment it was left at, before the view played on).
    const left = leftAt.current;
    leftAt.current = null;
    const gridHere = atIn(parseRoute(window.location.hash).path);
    if (left !== null && left.id === was && gridHere !== null && gridHere !== left.at) {
      if (left.paused) gridClock.pause();
      else gridClock.resume();
      window.location.replace(liveHref(undefined, left.at));
    }
    // A pick that was never drawn is no longer waiting for the focus either.
    pickedHere.current = null;
    const back = lastChosen.current ?? was;
    lastChosen.current = null;
    if (scrolledTo.current !== null) {
      gridScrollBack.current = scrollGridBack(
        grid.current,
        scrolledTo.current,
        scrolledOwn.current,
      );
    }
    scrolledTo.current = null;
    scrolledOwn.current = false;
    const tile = [...(grid.current?.querySelectorAll<HTMLElement>('[data-device]') ?? [])].find(
      (figure) => figure.dataset.device === back,
    );
    const opener = tile?.querySelector<HTMLElement>('[data-open]');
    // The view's controls are gone with it, so the focus is nowhere, or still in the list; a
    // user who has gone elsewhere since (the rail, the top bar) keeps the focus there.
    const free = focusIsFree(grid.current);
    if (opener && free) {
      // The focus coming back is not the user's wish to open the camera again (see LiveTile).
      opener.dataset.returning = '';
      opener.focus({ preventScroll: true });
      delete opener.dataset.returning;
    }
    // The Live item of the rail or bottom bar was pressed: the grid is what is shown now, so the
    // focus goes to it (and "All cameras." is said), not left on the item pressed.
    const active = document.activeElement;
    if (
      !free &&
      active instanceof HTMLAnchorElement &&
      active.getAttribute('href') === liveHref()
    ) {
      grid.current?.focus({ preventScroll: true });
    }
    // Another camera was picked in the view than the one opened: the scroll position kept is
    // the first one's, so the tile with the focus is brought into view.
    if (free && tile && back !== openedFrom.current && typeof tile.scrollIntoView === 'function') {
      tile.scrollIntoView({ block: 'nearest' });
    }
    openedFrom.current = null;
  }, [stagedId, gridClock]);

  const stagedMode = stagedId !== null;
  // Where the scrollers go by the screen's shape (live/phoneLayout.ts): on a phone held upright the
  // one-camera view's stands under the picture and the grid's waits in a sheet. Every scroller
  // stands up: under the picture of an upright tablet, and over the right of
  // the picture of a phone held sideways, where the controls over the picture fade while watched.
  const landscape = useMediaQuery(PHONE_LANDSCAPE_QUERY);
  const stacked = useMediaQuery(STACKED_QUERY);
  // At 1300 px or less the other cameras lie under the picture, whatever View options say.
  const thumbsBottom = useMediaQuery(THUMBS_BOTTOM_QUERY);
  const phoneUpright = useMediaQuery(PHONE_UPRIGHT_QUERY);
  // View options (this browser) dock the grid's timeline and bring the strip back on a phone; the
  // grid playing a recording docks the timeline whatever they say.
  const layout = liveLayout({
    phoneUpright,
    landscape,
    gridTimeline,
    gridPlayback: gridMode,
    otherStrip,
  });
  // The phone's Live reads the grid's Alerts once: today's, over the cameras,
  // and the standing grid timeline's pictures from the same reading, over today and the time it shows.
  const alertsShown = layout.alerts && !stagedMode && devices.length > 0;
  const alertNow = useNow(TODAY_TICK_MS);
  const todayFromMs = clock.day(alertNow).fromMs;
  const [shownFromMs, setShownFromMs] = useState<number | null>(null);
  const onGridView = useCallback((fromMs: number) => {
    // To the minute: a pan moves the reading on rarely, not at every frame.
    const minute = Math.floor(fromMs / 60_000) * 60_000;
    setShownFromMs((was) => (was === minute ? was : minute));
  }, []);
  // The grid's standing scale on a phone held upright (live/phoneLayout.ts): the cameras are a
  // compact block over it, and its pictures are the Alerts of the same reading.
  const phoneGrid = !stagedMode && layout.gridScroller === 'phoneVertical';
  // The strip is the phone's feed: its chips choose Alerts, Detections, All events
  // or a view, as the Feed tab's picker does.
  const phoneFeed = useFeedState(alertsShown);
  const shareAlerts =
    alertsShown &&
    phoneGrid &&
    timelineEvents === phoneFeed.choice &&
    conditionCount(phoneFeed.filter) === 0 &&
    phoneFeed.saved === null;
  const alertMarks = useFeedMarks(
    phoneFeed.show,
    phoneFeed.filter,
    alertCameraIds,
    alertsShown,
    shareAlerts && shownFromMs !== null ? Math.min(todayFromMs, shownFromMs) : todayFromMs,
    alertNow,
  );
  // Today's Alerts and their type filter: the chips in the header's "⋯", the strip in the page.
  const todayAlerts = useTodayAlerts(alertMarks, todayFromMs);
  // One camera full screen on a phone (its own button): the controls over the picture fade as sideways.
  const [stageFull, setStageFull] = useState(false);
  useEffect(() => {
    const onChange = () => {
      // The phone's full screen only (`data-full`, set by the tile as the change comes in): the
      // tablet's and the desktop's keep their bar as it was.
      queueMicrotask(() => {
        setStageFull(document.fullscreenElement?.matches('figure[data-full]') === true);
      });
    };
    document.addEventListener('fullscreenchange', onChange);
    return () => {
      document.removeEventListener('fullscreenchange', onChange);
    };
  }, []);
  const idle = useIdle(page, stagedMode && (landscape || stageFull));

  // Full screen: the page itself, so that the cameras are all there is. Escape is
  // asked for while one camera is large, so that it goes back to the grid, not out of full screen.
  const wall = useWallFullscreen(page, stagedMode);
  const wallOn = wall.active;
  // Whether one camera may give way to another (the swipe and the picker): never while a panel,
  // a replay or calibration is open over it, where unsaved edits would be lost.
  const canSwitch =
    deviceIds.length > 1 &&
    !stageFull &&
    !wallOn &&
    !calibrating &&
    cameraSettings.tab === null &&
    !replay.open;
  // The phone's compact block over the grid's standing scale: not on the full screen wall, which
  // keeps its own layout. Above the block nothing but the cameras: "System status" is in the
  // header's "⋯" and opens in a sheet, and the "Cameras N" heading is read out, not shown.
  const phoneBlock = phoneGrid && devices.length > 0 && !wallOn;
  // "System status" is in the header's "⋯" on every phone held upright, and opens in a sheet
  // (the row of its own took the room of the cameras).
  const statusInMenu = layout.alerts && !stagedMode && devices.length > 0 && !wallOn;
  const [statusSheet, setStatusSheet] = useState(false);
  const closeStatusSheet = useCallback(() => {
    setStatusSheet(false);
  }, []);
  const openStatusSheet = useCallback(() => {
    setStatusSheet(true);
  }, []);
  const enterButton = useRef<HTMLButtonElement>(null);
  const wallScroll = useRef<number | null>(null);
  // Nothing moved for 3 s: the pointer, the hover-only overlays and the exit button step aside.
  const wallIdle = useIdle(page, wallOn, WALL_IDLE_MS);
  /** True when the press now going on the exit button found the wall idle. */
  const pressedIdle = useRef(false);
  const wallSize = useBoxSize(page, wallOn && !stagedMode);
  const wasWall = useRef(false);
  /** The grid's scroll as the wall is asked for: the wall's own layout may move it before we look. */
  /** The grid's own scroll in whole rows as the wall is asked for; put back once it scrolls again. */
  const wallGridScroll = useRef<number | null>(null);
  const rememberScroll = () => {
    wallScroll.current = wallBoxOf(page.current)?.scrollTop ?? null;
    const list = grid.current;
    wallGridScroll.current = list?.hasAttribute('data-scrolls') ? list.scrollTop : null;
  };
  /** Ends the watch that puts the scroll back after full screen (its observer and its timer). */
  const stopSettling = useRef<(() => void) | null>(null);
  useEffect(
    () => () => {
      stopSettling.current?.();
    },
    [],
  );
  /** The browser refused full screen: the position taken for it is not waiting for an exit. */
  const forgetScroll = () => {
    wallScroll.current = null;
    wallGridScroll.current = null;
  };
  useLayoutEffect(() => {
    const was = wasWall.current;
    wasWall.current = wallOn;
    if (wallOn && !was) {
      // Already taken as the wall was asked for: by now the wall's layout may have moved it.
      wallScroll.current ??= wallBoxOf(page.current)?.scrollTop ?? null;
    } else if (!wallOn && was) {
      // Back on the page as it was: the scroll position, and the focus on the button.
      const scroller = wallBoxOf(page.current);
      const target = wallScroll.current;
      if (scroller && target !== null) {
        scroller.scrollTop = target;
        // The screen may not be its old size yet, and a box too short for the position holds it
        // back: try again as the box grows, for a moment.
        if (Math.abs(scroller.scrollTop - target) > 1 && typeof ResizeObserver !== 'undefined') {
          const watch = new ResizeObserver(() => {
            scroller.scrollTop = target;
            if (Math.abs(scroller.scrollTop - target) <= 1) stopSettling.current?.();
          });
          watch.observe(scroller);
          const timer = window.setTimeout(() => {
            stopSettling.current?.();
          }, 1000);
          stopSettling.current = () => {
            watch.disconnect();
            window.clearTimeout(timer);
            stopSettling.current = null;
          };
        }
      }
      wallScroll.current = null;
      if (focusIsFree(page.current)) enterButton.current?.focus({ preventScroll: true });
    }
  }, [wallOn]);
  // F: full screen, on the grid, unless the keys are going into a text field or a dialog. On any
  // layout (`shortcutKey`: Russian types "а").
  const wallToggle = useEffectEvent(() => {
    if (!wallOn) rememberScroll();
    wall.toggle(forgetScroll);
  });
  const wallSupported = wall.supported;
  useEffect(() => {
    if (!wallSupported || stagedMode || devices.length === 0) return;
    const onKey = (event: KeyboardEvent) => {
      if (shortcutKey(event) !== 'f' || event.repeat || event.defaultPrevented) return;
      if (event.ctrlKey || event.metaKey || event.altKey) return;
      const target = event.target as HTMLElement | null;
      if (
        target?.closest('input, textarea, select, [contenteditable]:not([contenteditable="false"])')
      ) {
        return;
      }
      if (document.querySelector('[aria-modal="true"]')) return;
      event.preventDefault();
      wallToggle();
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
    };
  }, [wallSupported, stagedMode, devices.length]);
  // Columns (L7): the browser's choice for All cameras, fitted to the grid's own box.
  const [livePrefs] = useLivePrefs();
  // The tray of the bar's "⋯" gives the one-camera scroller of a phone a place for its event filter.
  const [menuNode, setMenuNode] = useState<HTMLElement | null>(null);
  const menuSlot = useMemo(() => ({ node: menuNode, set: setMenuNode }), [menuNode]);
  // And the reverse: its playhead line gives the bar's steps, play/pause and speed a place.
  const [playheadNode, setPlayheadNode] = useState<HTMLElement | null>(null);
  const playheadSlot = useMemo(
    () => ({ node: playheadNode, set: setPlayheadNode }),
    [playheadNode],
  );
  const viewportWidth = useSyncExternalStore(onWindowResize, windowWidth);
  const gridWidth = useGridWidth(grid, devices.length > 0);
  const tileGap = liveSettings.seamless ? 0 : WALL_GAP_PX;
  // The grid in rows of 16:9 tiles that fill its width, always, in the window
  // and in full screen: the columns below (on Auto the count with the biggest tiles that shows
  // every camera), rows as tall as the tiles, and the grid scrolls where they are taller than its
  // room. Not while one camera is large (its thumbnails are every camera), in the phone's
  // compact block over the grid's timeline, nor on a phone held upright (one column, the page
  // scrolls).
  const rowsOn = !stagedMode && !phoneBlock && !phoneUpright && devices.length > 0;
  const room = useFitRoom(
    grid,
    rowsOn,
    `${String(wallOn)} ${String(gridMode)} ${layout.gridScroller}`,
  );
  const columnsInput = {
    viewportWidth,
    // The room's width where it is measured: the grid's whole width, a scroll bar of its own
    // included, so a chosen count that scrolls never takes a column from Auto's number.
    gridWidth: room?.width ?? gridWidth,
    landscapePhone: landscape,
    phoneBlock,
    gap: tileGap,
  };
  const columnCount = gridColumns({
    ...columnsInput,
    count: devices.length,
    choice: livePrefs.columns,
  });
  // For View options: Auto's number now, and the most this box can show whatever the cameras (so
  // that a one-camera box still offers 2 to 6 on a phone).
  const autoColumnCount = gridColumns({ ...columnsInput, count: devices.length, choice: 'auto' });
  const mostColumnCount = gridColumns({ ...columnsInput, count: 6, choice: 6 });
  // Full screen on Auto keeps the wall fit: the biggest tiles that show every camera.
  const wallColumnCount =
    wallSize === null
      ? columnCount
      : pageColumns(devices.length, wallSize, tileGap, {
          columns: livePrefs.columns,
          viewportWidth,
          landscapePhone: landscape,
          fullScreen: true,
        });
  // Auto's own layout, worked out whatever the choice: View options shows its number beside Auto,
  // so the number is always the one Auto draws once picked. The room
  // never depends on the columns, so it is known before Auto is picked.
  const wallAutoColumnCount =
    wallSize === null
      ? autoColumnCount
      : pageColumns(devices.length, wallSize, tileGap, {
          columns: 'auto',
          viewportWidth,
          landscapePhone: landscape,
          fullScreen: true,
        });
  const screensInput =
    room === null
      ? null
      : {
          box: room,
          count: devices.length,
          gap: tileGap,
          minTile: minTileWidth(viewportWidth),
          scrollbar: room.scrollbar ?? 0,
        };
  const autoRows =
    screensInput === null
      ? null
      : gridScreens({
          ...screensInput,
          columns: wallOn ? wallAutoColumnCount : autoColumnCount,
          chosen: false,
        });
  const rows =
    screensInput === null || livePrefs.columns === 'auto'
      ? autoRows
      : gridScreens({
          ...screensInput,
          columns: wallOn ? wallColumnCount : columnCount,
          chosen: true,
        });
  /** The cameras on one screen: the first of each takes the grid's snap. */
  const perScreen = rows === null ? 0 : rows.rowsPerScreen * rows.columns;
  const rowsScroll = rows?.scrolls === true;
  // A wheel notch, a touchpad's swipe, PageDown and PageUp move the grid one screen, animated.
  useScreenSteps(
    grid,
    rows !== null && rowsScroll ? rows.rowHeight + tileGap : 0,
    rows !== null && rowsScroll ? rows.rowsPerScreen * (rows.rowHeight + tileGap) : 0,
  );
  // Back from full screen or one camera: the grid's own scroll as it was, put back again while the
  // rows settle (the window's room, the grid's width and so its columns come back a layout later).
  const rowsColumns = rows?.columns ?? 0;
  const rowHeight = rows?.rowHeight ?? 0;
  useLayoutEffect(() => {
    if (!wallOn && wallGridScroll.current !== null) {
      gridScrollBack.current = {
        top: wallGridScroll.current,
        until: performance.now() + SCROLL_BACK_MS,
      };
      wallGridScroll.current = null;
    }
    const back = gridScrollBack.current;
    const list = grid.current;
    if (back === null || list === null || wallOn || stagedMode || !rowsScroll) return;
    if (performance.now() > back.until) {
      gridScrollBack.current = null;
      return;
    }
    list.scrollTop = back.top;
  }, [wallOn, stagedMode, room, rowsScroll, rowsColumns, rowHeight]);
  const pausedAt = paused !== null && paused.id === stagedId ? paused.at : null;

  /** The thumbnails are one stop for the keyboard: the arrow keys, Home and End move in it. */
  const moveInList = (event: KeyboardEvent) => {
    const items = [
      ...(grid.current?.querySelectorAll<HTMLElement>('[data-current], [data-open]') ?? []),
    ];
    const at = items.indexOf(event.target as HTMLElement);
    if (at < 0) return;
    const moves: Record<string, number> = {
      ArrowDown: at + 1,
      ArrowRight: at + 1,
      ArrowUp: at - 1,
      ArrowLeft: at - 1,
      Home: 0,
      End: items.length - 1,
    };
    const to = moves[event.key];
    if (to === undefined) return;
    event.preventDefault();
    items[Math.max(0, Math.min(items.length - 1, to))]?.focus();
  };
  const moveRef = useRef(moveInList);
  useEffect(() => {
    moveRef.current = moveInList;
  });
  useEffect(() => {
    const list = grid.current;
    if (!stagedMode || !list) return;
    const onKey = (event: KeyboardEvent) => {
      moveRef.current(event);
    };
    list.addEventListener('keydown', onKey);
    return () => {
      list.removeEventListener('keydown', onKey);
    };
  }, [stagedMode]);

  return (
    <div
      ref={page}
      className={
        stagedMode
          ? `${styles.livePage} ${styles.liveStagedPage}`
          : devices.length > 0
            ? `${styles.livePage} ${styles.liveGridPage}`
            : styles.livePage
      }
      data-idle={idle ? '' : undefined}
      data-fullscreen={wallOn ? '' : undefined}
      // The camera's settings are open beside the picture, which narrows for them.
      data-panel={cameraSettings.tab !== null || replay.open ? '' : undefined}
      // Other cameras on the bottom (View options, and always at 1300 px or less): the wide layout
      // only. Stacked, they are a strip under the picture anyway; a phone held sideways leaves them out.
      data-thumbs={
        stagedMode && !stacked && !landscape && (thumbsBottom || livePrefs.thumbs === 'bottom')
          ? 'bottom'
          : undefined
      }
      // A phone held upright leaves the other cameras out of the one-camera view (live/phoneLayout.ts).
      data-strip={stagedMode && !layout.stageStrip ? 'off' : undefined}
      data-wall-idle={wallIdle ? '' : undefined}
      data-mode={stagedMode ? (stagedAt === null ? 'live' : 'playback') : undefined}
      data-grid={gridMode ? 'playback' : undefined}
      // A phone held upright with the grid's timeline: the cameras a compact block over its scale
      // (not on the full screen wall, which keeps its own layout).
      data-phone-grid={phoneBlock ? '' : undefined}
      // Whole rows: the grid takes the room it has, and scrolls itself where it must.
      data-whole-rows={rows === null ? undefined : ''}
    >
      {!stagedMode && (
        <SystemCards
          devices={devices}
          sheet={statusInMenu ? { open: statusSheet, onClose: closeStatusSheet } : undefined}
        />
      )}
      {canPlay && !stagedMode && devices.length > 0 && (
        // The same scroller as the one-camera view, for all the cameras: its track is where at
        // least one of them has footage, and a past time picked on it plays every tile. On the
        // left, between the cards and the pictures, as the one-camera view has it (the
        // thumbnails, the time, the picture); above the pictures on an upright tablet. A
        // phone held upright keeps it out of sight (live/GridTimelineDock.tsx), with no marks of
        // its own: the Alerts are over the list there; or, with View options' timeline and in
        // Playback, stands it under the cameras as the one-camera view's, the Alerts its pictures.
        <GridTimelineDock mode={layout.gridScroller}>
          <TimeScroller
            deviceId="all-cameras"
            cameras={gridCameras}
            clock={clock}
            playback={gridMode ? { time: gridPosition, at: gridAt ?? 0 } : null}
            onPlayAt={(atMs) => {
              scrub.release(atMs);
              pickGrid(atMs);
            }}
            onPreview={scrub.preview}
            onPreviewCancel={scrub.cancel}
            onLive={() => {
              // A drag let go at live seeks nothing: its stills go with it.
              scrub.cancel();
              goLive();
            }}
            onCoverage={setGridHeld}
            zoom={zoom}
            onZoom={setZoom}
            // On a phone held upright, the one-camera view's standing scale (PRs 266 and 274).
            phone={layout.gridScroller === 'phoneVertical'}
            gridMarks={
              layout.gridScroller !== 'hidden' && gridMarks
                ? {
                    ...gridMarks,
                    onOpen: openAtEvent,
                    // The phone's one reading of today's Alerts draws the pictures too.
                    ...(shareAlerts ? { shared: alertMarks, onView: onGridView } : {}),
                  }
                : null
            }
            // The column beside the pictures has the one-camera panel's tabs:
            // Detections lists every camera of the grid, whatever the timeline's marks show. A
            // phone keeps its own head.
            gridDetections={
              layout.gridScroller === 'column'
                ? { nameOf: nameOfCamera, onOpen: openAtEvent }
                : null
            }
          />
        </GridTimelineDock>
      )}
      <div
        className={styles.liveMain}
        data-live-main=""
        aria-busy={load.status === 'loading' || undefined}
      >
        {/* Always mounted, so that its text is a change a screen reader announces. A first load
            says nothing: the region is busy (README rule 24). */}
        <Status className="sr-only">{load.status === 'loading' ? null : announcement}</Status>
        {load.status === 'failed' && (
          <LoadFailure
            error={load.error}
            onRetry={() => {
              setLoad({ status: 'loading' });
              setAttempt((count) => count + 1);
            }}
          >
            <ErrorBlock title={t('loadFailure.cameras')} detail={describeError(load.error).title}>
              <Button
                onClick={() => {
                  setLoad({ status: 'loading' });
                  setAttempt((count) => count + 1);
                }}
              >
                {t('loadFailure.tryAgain')}
              </Button>
            </ErrorBlock>
          </LoadFailure>
        )}
        {unknown && (
          <p className={styles.message}>
            There is no camera “{opened}” on this server. <a href={liveHref()}>Show all cameras</a>
          </p>
        )}
        {load.status === 'ready' && devices.length === 0 && (
          <EmptyState
            icon={Camera}
            action={{
              label: 'Add a camera',
              onClick: () => {
                navigate('#/devices');
              },
            }}
          >
            No cameras yet
          </EmptyState>
        )}
        {devices.length > 0 && !wallOn && (
          // The Live header, in the app's top bar: no toolbar row above the tiles. Full
          // screen has no top bar, so it is not drawn there; the button comes back on the way out,
          // before the focus is put on it.
          <LiveHeader
            enterButton={enterButton}
            {...(phoneUpright && stagedId !== null
              ? {
                  // The camera's name with a ▾ in the title's place: another
                  // camera opens as a swipe opens it, Playback keeping its moment.
                  start: (
                    <CameraPicker
                      cameras={devices.filter((one) => one.id !== openedDeleted?.cameraId)}
                      deleted={
                        addressAt === null
                          ? []
                          : deletedCameras.map((camera) => ({
                              id: camera.cameraId,
                              name: camera.name ?? camera.cameraId,
                            }))
                      }
                      currentId={stagedId}
                      disabled={!canSwitch}
                      onPick={(id) => {
                        const next = devices.find((one) => one.id === id);
                        if (next && next.id !== openedDeleted?.cameraId) {
                          pickThumbnail(next);
                        } else if (addressAt !== null) {
                          // A deleted camera opens at the same moment, in Playback.
                          window.location.hash = liveHref(id, addressAt);
                        }
                      }}
                    />
                  ),
                }
              : {})}
            {...(statusInMenu ? { systemStatus: openStatusSheet } : {})}
            {...(layout.alertsOverGrid && !stagedMode && todayAlerts.types.length > 0
              ? { menuTop: <AlertTypeChips show={phoneFeed.show} today={todayAlerts} /> }
              : {})}
            fullscreen={
              stagedMode
                ? null
                : {
                    supported: wall.supported,
                    enter: () => {
                      rememberScroll();
                      wall.enter(forgetScroll);
                    },
                  }
            }
            viewOptions={
              <ViewOptions
                settings={liveSettings}
                autoColumns={autoRows?.columns ?? autoColumnCount}
                mostColumns={mostColumnCount}
                {...(canPlay && !stagedMode && devices.length > 0 ? { timelineCameras } : {})}
              />
            }
          />
        )}
        {wallOn && (
          <button
            type="button"
            className={styles.wallExit}
            aria-label="Exit full screen"
            title="Exit full screen"
            // A press while the overlays are hidden only brings them back: it is not an exit.
            onPointerDownCapture={() => {
              pressedIdle.current = wallIdle;
            }}
            onClick={() => {
              const ignore = pressedIdle.current;
              pressedIdle.current = false;
              if (!ignore) wall.exit();
            }}
          >
            <Icon icon={Minimize} />
          </button>
        )}
        {layout.alerts && !stagedMode && !wallOn && devices.length > 0 && (
          // A phone held upright: today's Alerts over the cameras, then the
          // cameras under their count. With the grid's standing scale the Alerts are its pictures.
          <>
            {layout.alertsOverGrid && (
              <PhoneAlerts
                show={phoneFeed.show}
                {...(phoneFeed.saved ? { savedName: phoneFeed.saved.name } : {})}
                picker={
                  <FeedPicker
                    choice={phoneFeed.choice}
                    onChoose={phoneFeed.choose}
                    lists={phoneFeed.filters.lists}
                  />
                }
                today={todayAlerts}
                nameOf={nameOfCamera}
                clock={clock}
                onOpen={openAtEvent}
              />
            )}
            <h2 className={phoneBlock ? 'sr-only' : styles.camerasLabel}>
              <TitleCount title="Cameras" count={devices.length} />
            </h2>
          </>
        )}
        {devices.length > 0 && (
          <StageSlots menu={menuSlot} playhead={playheadSlot}>
            <ReplayEntryContext value={replay.entry}>
              <LiveGridContext value={shared}>
                {/*
              The same list in both layouts, never wrapped anew: its tiles, their sockets and
              their pictures stay as they are when the one-camera view opens and closes.
            */}
                <ul
                  ref={grid}
                  className={
                    stagedMode ? `${styles.liveGrid} ${styles.thumbList}` : styles.liveGrid
                  }
                  data-seamless={!stagedMode && liveSettings.seamless ? '' : undefined}
                  // A number chosen under Columns, not Auto (View options).
                  data-columns={
                    stagedMode || livePrefs.columns === 'auto' ? undefined : livePrefs.columns
                  }
                  aria-label="Cameras"
                  tabIndex={-1}
                  data-whole-rows={rows === null ? undefined : ''}
                  data-scrolls={rowsScroll ? '' : undefined}
                  // The room's height caps the tiles: columns of `--live-tile-width` from the left.
                  data-capped={rows?.capped === true && !stagedMode ? '' : undefined}
                  data-rows-per-screen={rows === null ? undefined : rows.rowsPerScreen}
                  style={
                    rows === null || room === null
                      ? ({
                          '--live-columns': wallOn && !stagedMode ? wallColumnCount : columnCount,
                        } as CSSProperties)
                      : ({
                          '--live-columns': rows.columns,
                          // Whole screens of rows: the last one's empty places keep their room, so
                          // the grid can come to rest on it.
                          '--live-row-height': `${String(rows.rowHeight)}px`,
                          '--live-tile-width': `${String(rows.tileWidth)}px`,
                          // Scrolling, whole screens of rows: the last one's empty places keep
                          // their room, so the grid can come to rest on its top.
                          ...(rows.scrolls
                            ? { '--live-rows': rows.screens * rows.rowsPerScreen }
                            : {}),
                          '--live-room': `${String(room.height)}px`,
                        } as CSSProperties)
                  }
                >
                  {devices.map((device, index) => {
                    const roles = device.streams.map((stream) => stream.role);
                    // The live quality setting decides, and the viewer's own choice for the moment
                    // wins (liveQuality.ts). A camera with one stream plays what there is. A
                    // thumbnail beside the view plays the sub stream whatever the grid's choice
                    // (which comes back on the way out): main streams at thumbnail size cost the
                    // box and the browser for nothing.
                    const setting = liveSettings.qualityOf(device.id);
                    const gridRole = streamFor(
                      setting,
                      stagedMode ? 'thumbnail' : 'grid',
                      roles,
                      chosen[device.id] ?? (zoomMain[device.id] ? 'main' : undefined),
                    );
                    const staged = device.id === stagedId;
                    const stageRole = streamFor(setting, 'stage', roles, quality[device.id]);
                    const role = staged ? stageRole : gridRole;
                    const playing = device.streams.find((stream) => stream.role === role);
                    const codecs = Object.fromEntries(
                      device.streams.map((stream) => [stream.role, stream.codec]),
                    ) as Partial<Record<StreamRole, string | null>>;
                    return (
                      <li
                        key={device.id}
                        className={staged ? styles.stageSlot : undefined}
                        // The first camera of each screen: where the grid comes to rest.
                        data-screen-start={
                          rowsScroll && perScreen > 0 && index % perScreen === 0 ? '' : undefined
                        }
                      >
                        {staged && (
                          // The thumbnail of the camera shown large: its picture is up there. It is
                          // the list's one stop for the keyboard; the arrow keys move from it.
                          <button
                            type="button"
                            className={styles.thumbCurrent}
                            data-current={device.id}
                            aria-current="true"
                            aria-label={`${device.name}, shown large`}
                            onClick={() => {
                              grid.current
                                ?.querySelector<HTMLElement>(`figure[data-device] h2`)
                                ?.focus();
                            }}
                          >
                            <span className={styles.thumbCurrentPill}>{device.name}</span>
                            <span className={styles.thumbCurrentNote}>Shown large</span>
                          </button>
                        )}
                        {canPlay && staged && (
                          // Here, between the list's stop and the picture, so that the keyboard
                          // goes as the screen reads: the thumbnails, the time, the picture.
                          <TimeScroller
                            deviceId={device.id}
                            liveless={openedDeleted !== null}
                            eventMarks
                            cameraName={device.name}
                            streams={roles}
                            mainRecorded={device.recordedStreams !== 'sub'}
                            clock={clock}
                            heldAt={pausedAt}
                            playback={
                              addressAt === null ? null : { time: playback.time, at: addressAt }
                            }
                            onPlayAt={(timeMs) => {
                              dragFromLive.current = false;
                              playback.seek(timeMs);
                            }}
                            // A preview of the picture while the handle is dragged.
                            onPreview={previewAt}
                            onPreviewCancel={cancelPreviewAt}
                            onLive={() => {
                              dragFromLive.current = false;
                              goLive();
                            }}
                            neighbours={neighbours}
                            onJump={playback.jump}
                            onCoverage={setHeld}
                            zoom={zoom}
                            onZoom={setZoom}
                            phone={layout.phoneScroller}
                            range={
                              clipRange.range === null
                                ? null
                                : { value: clipRange.range, onChange: clipRange.change }
                            }
                          />
                        )}
                        <LiveTile
                          deviceId={device.id}
                          name={device.name}
                          stream={role}
                          codec={playing?.codec}
                          codecs={codecs}
                          frameRate={playing?.frameRate}
                          offline={isUnreachable(device.status)}
                          deviceStatus={device.status}
                          privacyMasks={device.privacyMasks ?? []}
                          order={index}
                          prepareMain={preparesMain(setting)}
                          // The first open waits for the live settings, 300 ms at most: no sub
                          // stream opened for a camera set to high, then handed over to main.
                          // A deleted camera never connects: while its Playback moment is found
                          // (the view is not yet in Playback), its tile waits as for the settings.
                          hold={!liveSettings.ready || device.id === openedDeleted?.cameraId}
                          streams={roles}
                          // A thumbnail is one target, which shows its camera large; its name leads
                          // nowhere else.
                          // In the grid's Playback the name opens the camera at the grid's moment,
                          // as the picture does: the Recordings address would open it an hour ago.
                          href={
                            stagedMode && !staged
                              ? undefined
                              : gridMode && gridAt !== null
                                ? liveHref(device.id, gridAt)
                                : canPlay
                                  ? `#/timeline/${encodeURIComponent(device.id)}`
                                  : liveHref(device.id)
                          }
                          onLinkClick={
                            gridMode
                              ? () => {
                                  open(device);
                                }
                              : undefined
                          }
                          linkTitle={canPlay ? undefined : `Open ${device.name} large`}
                          openTabIndex={stagedMode ? -1 : undefined}
                          labels={liveSettings.labels}
                          quiet={wallIdle}
                          scrubStill={stagedMode ? null : (scrub.stills.get(device.id) ?? null)}
                          scrubReleasedAt={scrub.releasedAt}
                          dim={liveSettings.dim}
                          fit={liveSettings.fitOf(device.id)}
                          zoomable={!stagedMode}
                          // A speaker on the grid's tiles and the camera shown large, none on the
                          // thumbnails beside it.
                          sound={!stagedMode || staged}
                          // Zoomed in past 1.5× on auto, a tile on sub goes to main if the grid has a
                          // place to spare for it (the tile says so; the live view only picks the stream).
                          zoomUpgrade={
                            !stagedMode &&
                            !gridMode &&
                            setting === 'auto' &&
                            roles.includes('main') &&
                            roles.includes('sub') &&
                            gridRole === 'sub'
                              ? () => {
                                  setZoomMain((previous) => ({ ...previous, [device.id]: true }));
                                }
                              : undefined
                          }
                          zoomRelease={() => {
                            setZoomMain((previous) =>
                              previous[device.id] ? { ...previous, [device.id]: false } : previous,
                            );
                          }}
                          onStreamChange={
                            stagedMode
                              ? undefined
                              : (next: StreamRole | null) => {
                                  // Null is Auto (L6's tile menu): the tile's own pick is cleared.
                                  setChosen((previous) => {
                                    if (next !== null) return { ...previous, [device.id]: next };
                                    if (!(device.id in previous)) return previous;
                                    const rest = { ...previous };
                                    // eslint-disable-next-line @typescript-eslint/no-dynamic-delete
                                    delete rest[device.id];
                                    return rest;
                                  });
                                }
                          }
                          onOpen={() => {
                            if (stagedMode) pickThumbnail(device);
                            else open(device);
                          }}
                          gridPlayback={{
                            device,
                            // In the grid's Playback every tile; beside the large view in Playback
                            // the thumbnails, if the setting says so.
                            active: gridMode || followThumbs,
                            at: gridMode ? gridAt : followThumbs ? addressAt : null,
                            clock: gridClock,
                            labelTime: gridLabel,
                            footage: gridMode ? footageOfCamera : thumbFootage,
                            // Low quality in the grid; the live quality setting and the tile's own
                            // Sub/Main switch decide (Auto is sub in the grid).
                            wanted: gridRole,
                          }}
                          stage={
                            staged
                              ? {
                                  focusHeading: pickedId !== device.id,
                                  recordedRef,
                                  // The camera's PTZ settings opened this view to calibrate click to move (live only).
                                  calibrate: calibrating && addressAt === null,
                                  settings: cameraSettings.button,
                                  panelOpen: cameraSettings.tab !== null || replay.open,
                                  replay: replay.overlay,
                                  zones: cameraSettings.zoneStage,
                                  // A phone held upright swipes the picture to the next camera in
                                  // the grid's order, as the strip picks one:
                                  // Playback keeps its moment, live stays live.
                                  swipe: phoneUpright ? (
                                    <CameraSwipe
                                      ids={deviceIds}
                                      current={device.id}
                                      enabled={canSwitch}
                                      onSwitch={(id) => {
                                        const next = devices.find((one) => one.id === id);
                                        if (!next) return false;
                                        pickThumbnail(next);
                                        return true;
                                      }}
                                    />
                                  ) : undefined,
                                  // Zoomed in past 1.5× on auto: the main stream, the point of
                                  // zooming. A hand-over like the LQ/HQ button's, once; low keeps sub.
                                  onZoomedIn: () => {
                                    if (
                                      setting === 'auto' &&
                                      roles.includes('main') &&
                                      roles.includes('sub') &&
                                      stageRole === 'sub'
                                    ) {
                                      setQuality((previous) => ({
                                        ...previous,
                                        [device.id]: 'main',
                                      }));
                                    }
                                  },
                                  playback: {
                                    active: addressAt !== null,
                                    at: addressAt,
                                    view: playback,
                                    coverage: held,
                                    neighbours,
                                    onLive: goLive,
                                    range: clipRange,
                                    onQuality: (next) => {
                                      rememberRecordedChoice(device.id, next);
                                      setRecordedQuality((previous) => ({
                                        ...previous,
                                        [device.id]: next,
                                      }));
                                      playback.changeRole(next);
                                    },
                                  },
                                  pause: {
                                    at: pausedAt,
                                    onChange: (at) => {
                                      setPaused(at === null ? null : { id: device.id, at });
                                    },
                                  },
                                  quality:
                                    roles.includes('main') && roles.includes('sub')
                                      ? {
                                          value: stageRole,
                                          onChange: (next) => {
                                            setQuality((previous) => ({
                                              ...previous,
                                              [device.id]: next,
                                            }));
                                          },
                                        }
                                      : undefined,
                                }
                              : undefined
                          }
                        />
                      </li>
                    );
                  })}
                </ul>
              </LiveGridContext>
            </ReplayEntryContext>
          </StageSlots>
        )}
        {gridMode && <DeletedCamerasGroup cameras={deletedCameras} at={gridAt ?? 0} />}
        {gridMode && devices.length > 0 && (
          <div className={styles.gridBar}>
            <PlaybackControls
              name="all cameras"
              figure={page}
              playback={gridView}
              coverage={null}
              streams={[]}
              onQuality={noQuality}
              announce={shared.announce}
              fallbackAt={gridAt}
              onLive={goLive}
              liveButton={layout.gridScroller === 'hidden'}
              speeds={GRID_SPEEDS}
            />
          </div>
        )}
      </div>
      {cameraSettings.panel}
      {replay.panel}
    </div>
  );
}

/**
 * The places one camera's bar and its standing scroller give each other on a phone held upright:
 * the bar's row a place for the scroller's event filter, the scroller's playhead line one for the
 * bar's steps, play/pause and speed.
 */
function StageSlots({
  menu,
  playhead,
  children,
}: {
  menu: StageMenuSlot;
  playhead: PlayheadSlot;
  children: ReactNode;
}) {
  return (
    <StageMenuSlotContext value={menu}>
      <PlayheadSlotContext value={playhead}>{children}</PlayheadSlotContext>
    </StageMenuSlotContext>
  );
}
