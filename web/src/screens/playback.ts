/*
 * Playback in the one-camera view: the recorded player (video/recordedPlayer.ts) driven by the
 * address (`?at=<UTC ms>`), and what the scroller and the control bar need of it. The view is in
 * Playback while the address has a moment; the player's own work (which file plays when, gaps,
 * the segment being written, retention) is the same as ever.
 */
import {
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type RefObject,
} from 'react';
import { useApi } from '../api/context';
import { sessionLost } from '../api/sessionLost';
import type {
  Coverage,
  Device,
  RecordedSegment,
  SegmentAudio,
  SegmentList,
  StreamRole,
} from '../api/types';
import { firstHeard } from '../audio/recordedFormat';
import { FetchBytesContext } from '../video/context';
import { PreviewSeeker } from '../video/previewSeeker';
import { RecordedPlayer, type PlaybackNote, type PlaybackState } from '../video/recordedPlayer';
import { nextFootageOf, type LoadedCoverage } from './nextFootage';
import { FILLER, inBriefHole, inStall, skipFill, worthFilling } from './holeFill';
import { hasFootageAt, qualitiesOf, type Qualities } from './scrollerTrack';
import {
  footageOf,
  frameDurationMs,
  FrameMeter,
  isKeyframeSpeed,
  stepTarget,
  type PlaybackSpeed,
} from './stepping';
import { useStillLoader } from '../search/stills';
import {
  KeyframeWalk,
  WALK_AHEAD,
  WALK_AHEAD_DECODED,
  WalkPictures,
  type WalkFootage,
} from '../video/keyframeWalk';
import { useKeyframeSource } from '../video/keyframeSource';
import type { PictureSource } from './pictureLayer';
import type { HeldFrame } from './StageControls';
import { causesIn, QUALITY_WORDS } from './timelineWords';
import { heardSegments, indexingRefused, isIndexingProblem } from './recordingsIndexing';
import type { ZoneClock } from './zoneClock';

/** A hidden tab keeps its recording this long before it lets go of it. */
export const HIDDEN_RELEASE_MS = 2000;

/** A moment that changes and is read by whoever draws it: the picture's time, a few times a second. */
export class TimeCell {
  private current: number | null = null;
  private readonly listeners = new Set<() => void>();

  get value(): number | null {
    return this.current;
  }

  set(value: number | null): void {
    if (value === this.current) return;
    this.current = value;
    for (const listener of this.listeners) listener();
  }

  readonly subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };
}

const NO_CELL = new TimeCell();

/** The cell's moment, or null; the reader draws again at each change. */
export function useTime(cell: TimeCell | null | undefined): number | null {
  const used = cell ?? NO_CELL;
  return useSyncExternalStore(used.subscribe, () => used.value);
}

/**
 * The last frame held on a canvas over the video while a preview fetches another file (the video
 * loses its picture when its source is replaced). The player tells it, the tile listens: told
 * before the source goes, so the tile paints at once, not at its next render.
 */
export class PictureHold {
  private readonly listeners = new Set<
    (on: boolean, discard: boolean, from?: HTMLImageElement | HeldFrame) => void
  >();
  private held = false;

  get on(): boolean {
    return this.held;
  }

  /**
   * Holds (`on`) or lets go. Told to hold while it holds already, it does nothing: the copy of the
   * first frame stays (a second switch before the first has a frame must not copy an empty video).
   * `discard` lets go and drops the copy at once, with no fade: the frame is of a picture that is
   * not the next one (another camera). `from`: the picture to copy when it is not the video's (the
   * keyframe shown at 32× and above).
   */
  set(on: boolean, discard = false, from?: HTMLImageElement | HeldFrame): void {
    if (on && this.held) return;
    this.held = on;
    for (const listener of this.listeners) {
      if (from === undefined) listener(on, discard);
      else listener(on, discard, from);
    }
  }

  subscribe(
    listener: (on: boolean, discard: boolean, from?: HTMLImageElement | HeldFrame) => void,
  ): () => void {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  }
}

/** What a preview shows: a frame near the dragged moment, or the held frame because nothing is recorded there. */
export type PreviewState = 'frame' | 'none';

const previewClock = (): number => performance.now();

/** What the tile, the scroller and the control bar share of the playback. */
export interface PlaybackView {
  /**
   * While the scroller's handle is dragged: the picture shows the keyframe near the dragged
   * moment ('frame'), paused; or, where nothing is recorded, the frame it had ('none').
   */
  previewing: PreviewState | null;
  /** The frame held while a preview fetches another file. */
  pictureHold: PictureHold;
  /**
   * Shows the picture near a moment, from the low quality stream, paused (throttled: one seek at
   * a time, one in 120 ms, the newest moment wins). Ended by a seek, `jump` and the like, which
   * play the moment exactly, or by `cancelPreview`.
   */
  preview: (timeMs: number) => void;
  /** The drag ended without a seek: the picture goes back to where it was, and plays on as before. */
  cancelPreview: () => void;
  /** The wall-clock time of the picture, ticking while it plays. */
  time: TimeCell;
  state: PlaybackState;
  detail?: string;
  /** The stream that plays. */
  role: StreamRole;
  /**
   * Low quality plays over a hole of the high quality stream, which has no footage there (a stall
   * of the camera): the picture is marked (`holeFill.ts`). `role` stays the quality wanted.
   */
  filling: boolean;
  paused: boolean;
  speed: PlaybackSpeed;
  /** Something the player did that was not asked for, in words. */
  note: string | null;
  /** Plays from a moment; the address says so too. */
  seek: (timeMs: number) => void;
  togglePause: () => void;
  /** Plays from a moment, resuming first when the picture is paused: a jump to another recording. */
  jump: (timeMs: number) => void;
  /** Pauses the picture; nothing when it is paused already. */
  pause: () => void;
  /**
   * Steps from where the picture is by `deltaMs` (negative for back), as a seek does at a gap:
   * forward to the next footage, backward to the last frame of the footage before.
   */
  step: (deltaMs: number) => void;
  /** Pauses, then steps one frame back or forward, landing on that frame exactly. */
  stepFrame: (direction: 'back' | 'forward') => void;
  /** How long one frame is now, in milliseconds (the stream's rate, else measured, else 40). */
  frameMs: () => number;
  setSpeed: (speed: PlaybackSpeed) => void;
  /** Plays the stream, from where the picture is. */
  changeRole: (role: StreamRole) => void;
  /** The segment whose file was fetched last and how long it took to answer (the stats overlay); null before the first. */
  lastFetch?: () => { startMs: number; fetchMs: number } | null;
  /** The files of the run fetched with sound and how many came silent (the stats overlay); null without sound. */
  soundFiles?: () => { silent: number; fetched: number } | null;
  /**
   * The sound of the footage at the picture: the first audio that can still be heard from
   * the segment under the picture on, null where none is recorded, undefined until a listing has
   * said (the speaker waits for it). For the tile's sound (`useTileAudio`'s `recorded`).
   */
  audio?: SegmentAudio | null;
  /**
   * The run's sound, or null for none (muted playback fetches no audio). A change is a new
   * player from the picture's moment, its frame held until the new one has a picture, paused if
   * it was; the same sound again changes nothing.
   */
  setSound?: (sound: RecordedSound | null) => void;
  /**
   * At 32× and above (the one-camera view): the keyframe on screen, an address of its still or a
   * keyframe decoded here (`keyframeSource.ts`), over the video, which is not played; null
   * otherwise (`video/keyframeWalk.ts`).
   */
  keyframe?: PictureSource | null;
  /** The tile tells it has drawn a keyframe of the walk (`HeldPicture`'s `onShown`). */
  keyframeShown?: (src: string, picture: HeldFrame) => void;
}

/** The sound of a playback run: the view's `audio=` and the audio's MSE type (`recordedFormatFor`). */
export interface RecordedSound {
  audio: string;
  mime: string;
  /** The browser does not play this picture and sound in one buffer: the run plays on muted. */
  onFailed: (failure: 'unsupported') => void;
}

/**
 * The audio at `timeMs` of the segments listed: from the segment under it, the first that can be
 * heard (the run's one format); null where none can; undefined where no listed segment holds the moment.
 */
export function audioAt(
  segments: readonly RecordedSegment[],
  timeMs: number,
): SegmentAudio | null | undefined {
  const index = segments.findIndex((segment) => {
    const start = Date.parse(segment.start);
    return timeMs >= start && timeMs < start + segment.durationMs;
  });
  if (index < 0) return undefined;
  return firstHeard(segments.slice(index));
}

export interface UsePlaybackOptions {
  /** The camera shown large (or played in the grid), or null. */
  device: Pick<Device, 'id' | 'streams'> | null;
  /** The moment the address asks for, or null for live. */
  at: number | null;
  /** The stream the viewer wants: main is HQ. */
  wanted: StreamRole;
  /** The coverage the scroller holds, for the player's jumps and the choice of stream. */
  coverage: () => LoadedCoverage | null;
  clock: ZoneClock;
  /** A moment was picked: the address is to say it. */
  onAddress: (timeMs: number) => void;
  /**
   * Asked once when the address brings a new moment: true when the picture is to open paused
   * there (a camera opened from the grid in Playback while its clock was paused).
   */
  takePause?: () => boolean;
  /**
   * 32× and above walk keyframes instead of playing the video (the one-camera view). Without it
   * (the grid's tiles, the event player) the video plays at most at 16×.
   */
  keyframes?: boolean;
}

interface WalkCoverage {
  /** The footage of either quality, merged: what the walk goes over. */
  spans: WalkFootage['spans'];
  qualities: Qualities;
}

/** What the walk needs of a coverage, worked out once per coverage the scroller holds. */
const walkCoverages = new WeakMap<Coverage, WalkCoverage>();
function walkCoverageOf(coverage: Coverage, roles: readonly StreamRole[]): WalkCoverage {
  const had = walkCoverages.get(coverage);
  if (had) return had;
  const made = { spans: footageOf(coverage) ?? [], qualities: qualitiesOf(coverage, roles) };
  walkCoverages.set(coverage, made);
  return made;
}

const OTHER: Record<StreamRole, StreamRole> = { sub: 'main', main: 'sub' };

/** Notes a moment among the last few written to the address. */
function remember(list: number[], atMs: number): void {
  list.push(atMs);
  if (list.length > 5) list.shift();
}

/** What the viewer is told when the quality they want is not kept at the moment. */
const ONLY_WORDS: Record<StreamRole, string> = {
  sub: 'Only low quality is kept here.',
  main: 'Only high quality is kept here.',
};

export function usePlayback({
  device,
  at,
  wanted,
  coverage,
  clock,
  onAddress,
  takePause,
  keyframes = false,
}: UsePlaybackOptions): {
  view: PlaybackView;
  /** The recording's video element, which the tile draws; kept apart from the view. */
  videoRef: RefObject<HTMLVideoElement | null>;
  /**
   * A picture is held over the video before the first player is made (the event player's last
   * frame of the item before): that player lets it go with its own first picture, as after a
   * switch of source. Call it before the first moment is played (a layout effect).
   */
  holdFirstPicture: () => void;
} {
  const api = useApi();
  const fetchBytes = useContext(FetchBytesContext);
  const videoRef = useRef<HTMLVideoElement>(null);
  const time = useMemo(() => new TimeCell(), []);
  const deviceId = device?.id ?? null;
  const streams = device?.streams;
  const roles = useMemo(() => streams?.map((stream) => stream.role) ?? [], [streams]);

  const [shown, setShown] = useState<{ state: PlaybackState; detail?: string; paused: boolean }>({
    state: 'idle',
    paused: false,
  });
  const [role, setRole] = useState<StreamRole>(wanted);
  const [note, setNote] = useState<string | null>(null);
  const [speed, setSpeedState] = useState<PlaybackSpeed>(1);

  /** The player, the stream it plays and the sound it was made with (null: muted). */
  const player = useRef<{
    role: StreamRole;
    player: RecordedPlayer;
    sound: RecordedSound | null;
  } | null>(null);
  /** The run's sound, for the next player made. */
  const sound = useRef<RecordedSound | null>(null);
  /**
   * The sound this browser refused, until the tile lets it go (`setSound(null)`): the tile gives
   * its sound at every draw, and one drawn before it has heard of the refusal gives it again.
   */
  const refused = useRef<Pick<RecordedSound, 'audio' | 'mime'> | null>(null);
  /** The segments the players have listed, by start, for the audio at the picture. */
  const listed = useRef(new Map<string, RecordedSegment>());
  const [heard, setHeard] = useState<{ audio: SegmentAudio | null | undefined; key: string }>({
    audio: undefined,
    key: '',
  });
  const hearAt = useCallback((timeMs: number | null) => {
    const segments = [...listed.current.values()].sort(
      (a, b) => Date.parse(a.start) - Date.parse(b.start),
    );
    const audio = timeMs === null ? undefined : audioAt(segments, timeMs);
    // A moment not listed yet (a seek) keeps what was said: the speaker does not blink.
    if (audio === undefined) return;
    const key = JSON.stringify(audio);
    setHeard((last) => (last.key === key ? last : { audio, key }));
  }, []);
  /** The picture's frame interval, measured from its frame callbacks. */
  const meter = useMemo(() => new FrameMeter(), []);
  /** The moments this hook last wrote into the address (a few, as quick picks echo back late): a change to one of them is its own. */
  const written = useRef<number[]>([]);
  /** The quality the viewer wants, while the other plays because only it has footage here. */
  const fellBack = useRef<StreamRole | null>(null);
  /**
   * Another camera was picked while the picture was paused: the next camera's first player is
   * paused too (the viewer's pause goes with them from camera to camera).
   */
  const carryPause = useRef(false);
  const [fell, setFell] = useState<StreamRole | null>(null);
  /** The next player is made to fill a hole of the quality wanted (the picture says so), and not for want of footage (a note says that). */
  const fillNext = useRef(false);
  const [filling, setFilling] = useState(false);
  /** The other quality plays a stretch the player jumped over: the quality wanted waits until here (set for the next player only). */
  const lowUntilNext = useRef<number | null>(null);
  const lowUntil = useRef<number | null>(null);
  const speedRef = useRef<PlaybackSpeed>(1);
  const lastFetched = useRef<{ startMs: number; fetchMs: number } | null>(null);
  const latest = useRef({ wanted, coverage, clock, onAddress, roles, takePause });
  useEffect(() => {
    latest.current = { wanted, coverage, clock, onAddress, roles, takePause };
  });

  // The preview while the scroller's handle is dragged.
  const [previewing, setPreviewing] = useState<PreviewState | null>(null);
  /** A preview is on (a drag of the handle): the media source's 'loading' is not shown. */
  const previewOn = useRef(false);
  /** Where the picture was when the preview began, for a cancelled drag. */
  const previewOrigin = useRef<number | null>(null);
  const pictureHold = useMemo(() => new PictureHold(), []);
  /** The moment the preview was last asked for: asked again, it is not a new seek. */
  const lastPreviewAsked = useRef<number | null>(null);
  const seeker = useMemo(
    () =>
      new PreviewSeeker({
        now: previewClock,
        setTimer: (work, ms) => setTimeout(work, ms),
        clearTimer: (timer) => {
          clearTimeout(timer as ReturnType<typeof setTimeout>);
        },
      }),
    [],
  );
  /** The preview is over: nothing waits, and the label is the recording's again. */
  const endPreview = useCallback(() => {
    seeker.cancel();
    lastPreviewAsked.current = null;
    previewOn.current = false;
    setPreviewing(null);
  }, [seeker]);

  const stopPlayer = useCallback(() => {
    // Taken off first: a player that is stopped lets go of no frame it held (the one that
    // replaces it holds on to it), see `holdPicture` below.
    const old = player.current;
    player.current = null;
    old?.player.stop();
  }, []);

  // 32× and above in the one-camera view: a walk of keyframes instead of the video.
  const stills = useStillLoader();
  // Where this browser decodes the camera's keyframes, the walk shows them instead of stills.
  const keyframeSource = useKeyframeSource();
  const walk = useRef<KeyframeWalk | null>(null);
  const [keyframe, setKeyframe] = useState<PictureSource | null>(null);
  /**
   * The keyframe on screen as an image of its own, decoded before it is shown (so the tile's shows
   * it at once): it is the picture held when the video takes over.
   */
  const keyframeImage = useRef<HTMLImageElement | HeldFrame | null>(null);
  /** The video's frame is held until the walk's first keyframe is on screen. */
  const walkHeldUntilShown = useRef(false);
  /** The walk was paused by a drag of the handle (a preview): it goes on after the drag. */
  const walkOnAfterPreview = useRef(false);
  /** The walk was paused because the tab was hidden. */
  const walkOnWhenShown = useRef(false);
  /** The next player is made over a held picture (the walk's last keyframe): it lets it go. */
  const holdForNext = useRef(false);
  /** The walk's own pictures: a few, never among those the app keeps for the strip and Search. */
  const walkPictures = useRef<WalkPictures | null>(null);
  /** The tile drew a keyframe of the walk: it is the picture held on leaving, and the hold may go. */
  const keyframeShown = useCallback(
    (_src: string, picture: HeldFrame) => {
      if (walk.current === null) return;
      // What the tile drew (a still's image, or a keyframe decoded here) is the picture held.
      keyframeImage.current = picture;
      if (walkHeldUntilShown.current) {
        walkHeldUntilShown.current = false;
        pictureHold.set(false);
      }
    },
    [pictureHold],
  );
  const stopWalk = useCallback(() => {
    walk.current?.stop();
    walk.current = null;
    walkPictures.current?.clear();
    walkPictures.current = null;
    walkOnAfterPreview.current = false;
    walkOnWhenShown.current = false;
    keyframeImage.current = null;
    setKeyframe(null);
  }, []);

  const noteText = useCallback((made: PlaybackNote, forRole: StreamRole): string => {
    const { clock: zone, coverage: held } = latest.current;
    if (made.kind === 'removed') {
      return `The recording from ${zone.clock(made.fromMs)} to ${zone.clock(made.toMs)} was removed by retention after the timeline was drawn: skipped to the next footage.`;
    }
    if (made.kind === 'later') {
      return `No footage at ${zone.clock(made.askedMs)}: playing from ${zone.clock(made.atMs)}.`;
    }
    const drops = (held()?.value.drops ?? []).filter((drop) => drop.role === forRole);
    const causes = causesIn(drops, made.fromMs, made.toMs);
    const why =
      causes.length > 0 ? `footage was lost: ${causes.join('; ')}` : 'nothing was recorded';
    return `Skipped ${zone.clock(made.fromMs)} to ${zone.clock(made.toMs)}: ${why}.`;
  }, []);

  /** Leaves the walk for the video at a moment (set below, once `begin` and `choose` are made). */
  const leaveWalk = useRef<(fromMs: number, paused: boolean) => void>(() => undefined);
  /**
   * Walks keyframes from `fromMs` instead of playing the video: the stills of the low quality
   * stream (the high one where the camera has no other). The video's last frame is held until the
   * first keyframe is up; the video's player is stopped, and with it its sound.
   */
  const enterWalk = useCallback(
    (fromMs: number, paused: boolean) => {
      if (deviceId === null) return;
      const have = latest.current.roles;
      const lowFirst: StreamRole = have.includes('sub') ? 'sub' : (have[0] ?? 'main');
      /** The coverage held for this camera, if it holds the moment. */
      const held = (atMs?: number) => {
        const loaded = latest.current.coverage();
        if (!loaded || loaded.deviceId !== deviceId) return null;
        if (atMs !== undefined && (atMs < loaded.fromMs || atMs >= loaded.toMs)) return null;
        return { loaded, walked: walkCoverageOf(loaded.value, have) };
      };
      /**
       * The stream of a step's still, as a preview picks it: low quality where it has footage, the
       * other where only that one does; low quality where the coverage does not say.
       */
      const roleAt = (atMs: number): StreamRole => {
        const known = held(atMs);
        if (!known || hasFootageAt(known.walked.qualities, lowFirst, atMs)) return lowFirst;
        const other = OTHER[lowFirst];
        return have.includes(other) && hasFootageAt(known.walked.qualities, other, atMs)
          ? other
          : lowFirst;
      };
      if (player.current !== null) pictureHold.set(true);
      stopPlayer();
      walk.current?.stop();
      walkPictures.current?.clear();
      const pictures = new WalkPictures();
      walkPictures.current = pictures;
      walkOnAfterPreview.current = false;
      time.set(fromMs);
      // The video's last frame stays held until the walk's first keyframe is on screen.
      walkHeldUntilShown.current = true;
      // Null while it is made: the walk says its first moment from its constructor.
      let made: KeyframeWalk | null = null;
      made = new KeyframeWalk(
        {
          now: () => performance.now(),
          nowMs: () => Date.now(),
          footage: () => {
            const known = held();
            if (!known) return null;
            return {
              spans: known.walked.spans,
              loaded: { fromMs: known.loaded.fromMs, toMs: known.loaded.toMs },
            };
          },
          // Through the app's one loader (within the stills a session may have in the making), but
          // kept by the walk alone: the strip's and Search's pictures stay cached.
          load: async (atMs, signal) => {
            const role = roleAt(atMs);
            if (keyframeSource && !keyframeSource.unsupported(deviceId, role)) {
              // The recording's own keyframe, decoded here; the stills where it cannot be.
              const got = await keyframeSource.load(deviceId, role, atMs, signal);
              if (got.kind === 'picture') {
                pictures.add(got.picture);
                if (walkPictures.current !== pictures) pictures.clear();
                return { kind: 'picture', url: got.picture.key, keyframeAt: got.keyframeAt };
              }
              if (got.reason !== 'unsupported') return { kind: 'none', reason: got.reason };
            }
            const result = await stills.loadOwn(api.footageStillUrl(deviceId, atMs, role), signal);
            if (result.kind !== 'picture') return result;
            // The walk is over: its pictures went with it, and so does this one.
            pictures.add(result.url);
            if (walkPictures.current !== pictures) pictures.clear();
            return result;
          },
          onTime: (timeMs) => {
            if (walk.current === made) time.set(timeMs);
          },
          onPicture: (url) => {
            if (walk.current !== made) return;
            // Decoded and drawn by the tile (HeldPicture), which says when it is on screen
            // (`keyframeShown`); a late or broken one never replaces the picture there.
            pictures.show(url);
            // A picture let go of already (past the few the walk keeps) is not shown.
            const picture = pictures.get(url);
            if (picture !== null) setKeyframe(picture);
          },
          onEdge: (atMs) => {
            if (walk.current !== made) return;
            // Caught up with now or with the segment being written: the video plays on at 1×.
            speedRef.current = 1;
            setSpeedState(1);
            leaveWalk.current(atMs, false);
          },
          // Keyframes decoded here come quickly and cost the box no picture: more steps are asked
          // for ahead. A camera that cannot be decoded here keeps the stills' pace.
          ahead: () =>
            keyframeSource && !keyframeSource.unsupported(deviceId, lowFirst)
              ? WALK_AHEAD_DECODED
              : WALK_AHEAD,
        },
        fromMs,
        speedRef.current,
        paused,
      );
      walk.current = made;
      setShown({ state: paused ? 'paused' : 'playing', paused });
    },
    [api, deviceId, keyframeSource, pictureHold, stills, stopPlayer, time],
  );

  // The player of one stream, made when something is played; another stream is a new one.
  const start = useRef<(timeMs: number, forRole: StreamRole, said?: string) => Promise<void>>(() =>
    Promise.resolve(),
  );
  const begin = useCallback(
    (timeMs: number, forRole: StreamRole, said?: string, preview = false): Promise<void> => {
      const element = videoRef.current;
      if (!element || deviceId === null) return Promise.resolve();
      if (!preview) {
        // Playing a moment ends a preview: the exact picture, in the quality wanted.
        endPreview();
        setNote(said ?? null);
        setRole(forRole);
      }
      time.set(timeMs);
      const walking = walk.current;
      if (walking) {
        // At 32× and above the walk shows the moment. A drag of the handle pauses it while it lasts.
        if (preview && !walking.paused) {
          walking.pause();
          walkOnAfterPreview.current = true;
        }
        walking.seek(timeMs);
        if (!preview) {
          if (walkOnAfterPreview.current) walking.resume();
          walkOnAfterPreview.current = false;
          setShown({ state: walking.paused ? 'paused' : 'playing', paused: walking.paused });
        }
        return Promise.resolve();
      }
      const pausedNow = carryPause.current || (player.current?.player.paused ?? false);
      if (keyframes && !preview && isKeyframeSpeed(speedRef.current) && !pausedNow) {
        // Paused at these speeds, the video is kept: a frame step needs decoded frames.
        enterWalk(timeMs, false);
        return Promise.resolve();
      }
      let made: RecordedPlayer;
      // A preview fetches keyframes to look at, never the sound.
      const heardSound = preview ? null : sound.current;
      if (player.current?.role === forRole && player.current.sound === heardSound) {
        made = player.current.player;
      } else {
        // Another stream (a quality chosen, a hole filled from the other quality and back, a drag
        // of the handle and its release): the picture on screen is the old player's, and goes
        // with it. Its frame is held first (the tile paints it at once), and the new player
        // lets it go with its own first picture, so that no blank shows between the two. The
        // walk of keyframes left a picture held as well (`leaveWalk`).
        const swapped = player.current !== null || holdForNext.current;
        holdForNext.current = false;
        if (swapped) pictureHold.set(true);
        stopPlayer();
        const created: RecordedPlayer = new RecordedPlayer({
          holdingPicture: swapped,
          video: element,
          segments: async (fromMs, toMs) => {
            let found: SegmentList;
            try {
              found = await api.listSegments(deviceId, {
                stream: forRole,
                from: new Date(fromMs).toISOString(),
                to: new Date(toMs).toISOString(),
              });
            } catch (error) {
              // Still indexing after a restart: the note says so, and nothing here is known yet.
              if (!isIndexingProblem(error)) throw error;
              indexingRefused();
              return [];
            }
            heardSegments(found);
            // What they hold of sound, for the speaker (`audio`), while this player is the one.
            if (player.current?.player === created) {
              for (const segment of found) listed.current.set(segment.start, segment);
              hearAt(created.pictureTimeMs ?? time.value);
            }
            return found;
          },
          nextFootage: nextFootageOf(api, deviceId, forRole, () => latest.current.coverage()),
          // Muted, today's address; with sound, the view that carries it.
          url: (segment, view) =>
            view === undefined
              ? api.segmentUrl(deviceId, forRole, segment.start)
              : api.recordingUrl(deviceId, forRole, Date.parse(segment.start), view),
          audio:
            heardSound === null ? undefined : { audio: heardSound.audio, mime: heardSound.mime },
          onAudioFailed:
            heardSound === null
              ? undefined
              : (failure) => {
                  if (player.current?.player !== created) return;
                  // The player owns the restart: it plays on muted by itself (`soundRefused`).
                  // It is now this run's player without sound, so the `setSound(null)` the
                  // failure brings changes nothing and builds no second player.
                  sound.current = null;
                  refused.current = { audio: heardSound.audio, mime: heardSound.mime };
                  player.current.sound = null;
                  heardSound.onFailed(failure);
                },
          fetchBytes,
          onFetched: (startMs, fetchMs) => {
            lastFetched.current = { startMs, fetchMs };
          },
          onState: (state, detail) => {
            if (player.current?.player !== created) return;
            // A preview fetches files as it goes: that is not "Loading" for the viewer.
            if (previewOn.current && state === 'loading') return;
            setShown({ state, detail, paused: state === 'paused' });
          },
          holdPicture: (on) => {
            if (player.current?.player === created) pictureHold.set(on);
          },
          onTime: (timeMs) => {
            if (player.current?.player !== created) return;
            time.set(timeMs);
            hearAt(timeMs);
            // Fallen back to the other quality: the wanted one is back where it has footage again.
            const wantedRole = fellBack.current;
            const loaded = latest.current.coverage();
            if (
              wantedRole !== null &&
              wantedRole !== forRole &&
              loaded &&
              timeMs >= loaded.fromMs &&
              timeMs < loaded.toMs &&
              (lowUntil.current === null || timeMs >= lowUntil.current) &&
              hasFootageAt(qualitiesOf(loaded.value, latest.current.roles), wantedRole, timeMs)
            ) {
              fellBack.current = null;
              void start.current(timeMs, wantedRole);
            } else if (
              wantedRole === null &&
              forRole === latest.current.wanted &&
              loaded?.deviceId === deviceId &&
              latest.current.roles.includes(FILLER[forRole]) &&
              timeMs >= loaded.fromMs &&
              timeMs < loaded.toMs &&
              forRole === 'main' &&
              worthFilling(qualitiesOf(loaded.value, latest.current.roles), timeMs)
            ) {
              // High quality plays and the picture reaches a hole of it where low quality has
              // footage (a stall of the camera's main stream): low quality plays over the hole,
              // and the check above brings high quality back where its footage does.
              fellBack.current = forRole;
              fillNext.current = true;
              void start.current(timeMs, FILLER[forRole]);
            }
          },
          onNote: (told) => {
            if (player.current?.player !== created) return;
            if (told.kind === 'skipped' && forRole === latest.current.wanted) {
              // Footage of the other quality exists over the hole: play it, do not skip it.
              const loaded = latest.current.coverage();
              const other = OTHER[forRole];
              if (loaded && latest.current.roles.includes(other)) {
                const fill = skipFill(
                  qualitiesOf(loaded.value, latest.current.roles),
                  forRole,
                  told.fromMs,
                  told.toMs,
                );
                if (fill !== null) {
                  // Played from where the player stopped, which may be before the coverage's edge
                  // of the hole: the quality wanted comes back only where the player jumped to.
                  fellBack.current ??= forRole;
                  lowUntilNext.current = fill.untilMs;
                  fillNext.current = fill.stall;
                  void start.current(fill.atMs, other, fill.stall ? undefined : ONLY_WORDS[other]);
                  return;
                }
              }
            }
            if (told.kind === 'later') {
              // The footage asked for may be of the other quality, which the coverage knows now.
              const loaded = latest.current.coverage();
              const other = OTHER[forRole];
              if (loaded && latest.current.roles.includes(other)) {
                const q = qualitiesOf(loaded.value, latest.current.roles);
                if (
                  !hasFootageAt(q, forRole, told.askedMs) &&
                  hasFootageAt(q, other, told.askedMs)
                ) {
                  fellBack.current ??= forRole;
                  void start.current(
                    told.askedMs,
                    other,
                    `Only ${QUALITY_WORDS[other]} quality is kept for this moment.`,
                  );
                  return;
                }
              }
            }
            setNote(noteText(told, forRole));
          },
          onDiagnostic: (line) => {
            console.debug(line);
          },
          onSessionLost: () => {
            sessionLost.raise();
          },
        });
        player.current = { role: forRole, player: created, sound: heardSound };
        if (carryPause.current) {
          carryPause.current = false;
          created.pause();
        }
        made = created;
      }
      made.setRate(speedRef.current);
      if (preview) return made.previewSeek(timeMs);
      lowUntil.current = lowUntilNext.current;
      lowUntilNext.current = null;
      setFell(fellBack.current);
      setFilling(fillNext.current);
      fillNext.current = false;
      void made.seek(timeMs);
      return Promise.resolve();
    },
    [
      api,
      deviceId,
      endPreview,
      enterWalk,
      fetchBytes,
      hearAt,
      keyframes,
      noteText,
      pictureHold,
      stopPlayer,
      time,
    ],
  );
  useEffect(() => {
    start.current = begin;
  }, [begin]);

  /** The stream to play at a moment: the wanted one, or the other where only it has footage. */
  const choose = useCallback(
    (
      timeMs: number,
    ): {
      role: StreamRole;
      said?: string;
      /** Set when the other quality plays only because the wanted one has no footage here. */
      fellFrom?: StreamRole;
      /** Set when that is a stall of the wanted stream: the picture is marked, no words. */
      fill?: boolean;
    } => {
      const { wanted: want, coverage: held, roles: have } = latest.current;
      const forRole: StreamRole = have.includes(want) ? want : (have[0] ?? want);
      const loaded = held();
      const other = OTHER[forRole];
      if (loaded && have.includes(other) && timeMs >= loaded.fromMs && timeMs < loaded.toMs) {
        const q = qualitiesOf(loaded.value, have);
        if (!hasFootageAt(q, forRole, timeMs) && hasFootageAt(q, other, timeMs)) {
          // A stall of the camera's main stream is marked on the picture; a quality that was not kept is told in words.
          if (forRole === 'main' && inStall(q, timeMs)) {
            return { role: other, fellFrom: forRole, fill: true };
          }
          // A hole under two seconds keeps today's brief hold of the last frame: HQ plays on.
          if (forRole === 'main' && inBriefHole(q, timeMs)) return { role: forRole };
          return {
            role: other,
            said: `Only ${QUALITY_WORDS[other]} quality is kept for this moment.`,
            fellFrom: forRole,
          };
        }
      }
      return { role: forRole };
    },
    [],
  );

  useEffect(() => {
    leaveWalk.current = (fromMs, paused) => {
      const current = walk.current;
      if (!current) return;
      current.stop();
      walk.current = null;
      walkOnAfterPreview.current = false;
      walkOnWhenShown.current = false;
      // The keyframe on screen is held (copied before it goes) until the video has a picture.
      const shownPicture = keyframeImage.current;
      keyframeImage.current = null;
      if (shownPicture) pictureHold.set(true, false, shownPicture);
      // Copied: the walk's pictures can go.
      walkPictures.current?.clear();
      walkPictures.current = null;
      holdForNext.current = true;
      setKeyframe(null);
      carryPause.current = paused;
      const choice = choose(fromMs);
      fellBack.current = choice.fellFrom ?? null;
      fillNext.current = choice.fill === true;
      void begin(fromMs, choice.role, choice.said);
      carryPause.current = false;
    };
  });

  /**
   * The stream a preview takes the picture from at a moment: the low quality one, whose
   * keyframes are cheap to fetch and decode; the other where only it has footage; null where
   * neither does (the coverage held says so; without it the low quality is tried).
   */
  const previewRole = useCallback(
    (timeMs: number): StreamRole | null => {
      const { coverage: held, roles: have } = latest.current;
      const first: StreamRole = have.includes('sub') ? 'sub' : (have[0] ?? 'main');
      const loaded = held();
      if (
        !loaded ||
        loaded.deviceId !== deviceId ||
        timeMs < loaded.fromMs ||
        timeMs >= loaded.toMs
      ) {
        return first;
      }
      const q = qualitiesOf(loaded.value, have);
      if (hasFootageAt(q, first, timeMs)) return first;
      const other = OTHER[first];
      return have.includes(other) && hasFootageAt(q, other, timeMs) ? other : null;
    },
    [deviceId],
  );
  /** One preview seek, as the seeker runs it: settles when the picture is there. */
  const showPreview = useCallback(
    (timeMs: number): Promise<void> => {
      const forRole = previewRole(timeMs);
      if (forRole === null) {
        // Nothing recorded there: the frame on screen stays, and says so.
        setPreviewing('none');
        time.set(timeMs);
        return Promise.resolve();
      }
      setPreviewing('frame');
      return begin(timeMs, forRole, undefined, true);
    },
    [begin, previewRole, time],
  );
  const preview = useCallback(
    (timeMs: number) => {
      if (!previewOn.current) {
        previewOn.current = true;
        previewOrigin.current = player.current?.player.pictureTimeMs ?? time.value;
      }
      if (lastPreviewAsked.current === timeMs) return;
      lastPreviewAsked.current = timeMs;
      seeker.request(timeMs, showPreview);
    },
    [seeker, showPreview, time],
  );

  // Another camera, or leaving the view: what was playing or said was about the one before.
  useEffect(() => {
    const heardList = listed.current;
    return () => {
      carryPause.current = walk.current?.paused ?? player.current?.player.paused ?? false;
      stopWalk();
      holdForNext.current = false;
      stopPlayer();
      pictureHold.set(false, true);
      endPreview();
      written.current = [];
      fellBack.current = null;
      time.set(null);
      setShown({ state: 'idle', paused: false });
      setFell(null);
      setFilling(false);
      setNote(null);
      // What was heard was that camera's.
      heardList.clear();
      setHeard({ audio: undefined, key: '' });
    };
  }, [deviceId, endPreview, pictureHold, stopPlayer, stopWalk, time]);

  // The address asks for a moment (a reload, Back, a link) or for live.
  useEffect(() => {
    if (deviceId === null) {
      carryPause.current = false;
      return;
    }
    if (at === null) {
      carryPause.current = false;
      if (written.current.length > 0 || player.current !== null || walk.current !== null) {
        stopWalk();
        holdForNext.current = false;
        stopPlayer();
        pictureHold.set(false, true);
        endPreview();
        time.set(null);
        setShown({ state: 'idle', paused: false });
        setFell(null);
        setFilling(false);
        setNote(null);
      }
      written.current = [];
      fellBack.current = null;
      return;
    }
    // An echo of a moment this hook wrote: it and the older ones are done with. Any other moment
    // is the address changing under it (Back, a link): nothing written is still waiting.
    const echo = written.current.indexOf(at);
    if (echo >= 0) {
      written.current.splice(0, echo + 1);
      return;
    }
    written.current = [];
    // Opened paused (the grid's clock was): the first player is paused, as when a camera is picked.
    if (latest.current.takePause?.() === true) carryPause.current = true;
    const choice = choose(at);
    fellBack.current = choice.fellFrom ?? null;
    fillNext.current = choice.fill === true;
    void begin(at, choice.role, choice.said);
    // The first player took the pause if there was one to take (a player is made at once, before
    // anything is awaited); whatever is left must not pause a later, unrelated player.
    carryPause.current = false;
  }, [deviceId, at, begin, choose, endPreview, pictureHold, stopPlayer, stopWalk, time]);

  // A tab that is hidden lets go of the recording, and plays on when it is shown again.
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | null = null;
    const onChange = () => {
      if (timer !== null) clearTimeout(timer);
      timer = null;
      if (document.visibilityState === 'hidden') {
        timer = setTimeout(() => {
          player.current?.player.suspend();
          // The walk stands still while no one sees it, and asks for nothing.
          const walking = walk.current;
          if (walking && !walking.paused) {
            walking.pause();
            walkOnWhenShown.current = true;
          }
        }, HIDDEN_RELEASE_MS);
      } else {
        player.current?.player.wake();
        if (walkOnWhenShown.current) walk.current?.resume();
        walkOnWhenShown.current = false;
      }
    };
    document.addEventListener('visibilitychange', onChange);
    return () => {
      document.removeEventListener('visibilitychange', onChange);
      if (timer !== null) clearTimeout(timer);
    };
  }, []);

  // The recording's frame callbacks tell how long a frame is, for a stream whose rate is unknown.
  useEffect(() => {
    const video = videoRef.current;
    // jsdom and old browsers have no frame callback.
    if (!video || typeof video.requestVideoFrameCallback !== 'function') return;
    meter.reset();
    let handle = 0;
    const onFrame = (_now: number, metadata: VideoFrameCallbackMetadata) => {
      meter.sample(metadata.mediaTime, metadata.presentedFrames);
      handle = video.requestVideoFrameCallback(onFrame);
    };
    handle = video.requestVideoFrameCallback(onFrame);
    return () => {
      video.cancelVideoFrameCallback(handle);
    };
  }, [deviceId, meter]);

  const seek = useCallback(
    (timeMs: number) => {
      const target = Math.round(timeMs);
      remember(written.current, target);
      latest.current.onAddress(target);
      const choice = choose(target);
      fellBack.current = choice.fellFrom ?? null;
      fillNext.current = choice.fill === true;
      void begin(target, choice.role, choice.said);
    },
    [begin, choose],
  );

  const cancelPreview = useCallback(() => {
    if (!previewOn.current) return;
    const from = previewOrigin.current;
    previewOrigin.current = null;
    if (from === null) {
      endPreview();
      return;
    }
    // Back to where the picture was, and on as before (a viewer who had paused stays paused).
    const choice = choose(from);
    fellBack.current = choice.fellFrom ?? null;
    fillNext.current = choice.fill === true;
    void begin(from, choice.role, choice.said);
  }, [begin, choose, endPreview]);

  /** One frame: the stream's rate when the box measured it, else what the picture shows, else 40 ms. */
  const frameMs = (): number => {
    const stream = device?.streams.find((each) => each.role === (fell ?? role));
    return frameDurationMs(stream?.frameRate, meter.ms);
  };

  /** Where a step of `deltaMs` from `from` ends, with the gaps of the coverage held. */
  const landing = (from: number, deltaMs: number): number => {
    const loaded = latest.current.coverage();
    return stepTarget({
      from,
      deltaMs,
      frameMs: frameMs(),
      footage: loaded?.deviceId === deviceId ? footageOf(loaded.value) : null,
      loaded: loaded?.deviceId === deviceId ? { fromMs: loaded.fromMs, toMs: loaded.toMs } : null,
      nowMs: Date.now(),
    });
  };
  /** The speed chosen is walked in keyframes here. */
  const walkSpeed = () => keyframes && isKeyframeSpeed(speedRef.current);
  /** Plays a paused video on; at 32× and above the walk takes over from its picture instead. */
  const resumeAt = (current: RecordedPlayer) => {
    const from = current.pictureTimeMs ?? time.value;
    if (walkSpeed() && from !== null) enterWalk(from, false);
    else current.resume();
  };
  const view: PlaybackView = {
    time,
    previewing,
    pictureHold,
    preview,
    cancelPreview,
    state: shown.state,
    detail: shown.detail,
    // While the other quality plays only because this one has no footage here, the one wanted
    // is what the bar shows: choosing the other is then a choice that sticks.
    role: fell ?? role,
    filling,
    paused: shown.paused,
    speed,
    note,
    seek,
    togglePause: () => {
      const walking = walk.current;
      if (walking) {
        if (walking.paused) walking.resume();
        else walking.pause();
        setShown({ state: walking.paused ? 'paused' : 'playing', paused: walking.paused });
        return;
      }
      const current = player.current?.player;
      if (!current) return;
      if (current.paused) resumeAt(current);
      else current.pause();
    },
    jump: (timeMs) => {
      const walking = walk.current;
      if (walking?.paused) walking.resume();
      const current = player.current?.player;
      // At 32× and above the seek of a playing picture starts the walk there.
      if (current?.paused) current.resume();
      seek(timeMs);
    },
    pause: () => {
      const walking = walk.current;
      if (walking && !walking.paused) {
        walking.pause();
        setShown({ state: 'paused', paused: true });
        return;
      }
      const current = player.current?.player;
      if (current && !current.paused) current.pause();
    },
    step: (deltaMs) => {
      const from = player.current?.player.pictureTimeMs ?? time.value ?? at;
      if (from === null) return;
      seek(landing(from, deltaMs));
    },
    stepFrame: (direction) => {
      const walking = walk.current;
      // A frame step needs decoded frames: the walk hands over to the video, paused.
      if (walking) leaveWalk.current(walking.timeMs, true);
      const current = player.current?.player;
      // A frame is looked at, not played through: pause first, then land on it.
      if (current && !current.paused) current.pause();
      const from = current?.pictureTimeMs ?? time.value ?? at;
      if (from === null) return;
      const frame = frameMs();
      seek(landing(from, direction === 'back' ? -frame : frame));
    },
    frameMs,
    setSpeed: (next) => {
      speedRef.current = next;
      setSpeedState(next);
      const walking = walk.current;
      if (walking) {
        if (isKeyframeSpeed(next)) walking.setSpeed(next);
        else leaveWalk.current(walking.timeMs, walking.paused);
        return;
      }
      const current = player.current?.player;
      if (walkSpeed() && current && !current.paused && !previewOn.current) {
        enterWalk(current.pictureTimeMs ?? time.value ?? at ?? Date.now(), false);
        return;
      }
      current?.setRate(next);
    },
    keyframe,
    keyframeShown,
    lastFetch: () => lastFetched.current,
    soundFiles: () => player.current?.player.soundFiles ?? null,
    audio: heard.audio,
    setSound: (next) => {
      const no = refused.current;
      if (next !== null && no?.audio === next.audio && no.mime === next.mime) return;
      refused.current = null;
      const was = sound.current;
      if (
        was === null
          ? next === null
          : next !== null && was.audio === next.audio && was.mime === next.mime
      ) {
        // The same sound: only who is told of a failure may have changed.
        if (was !== null && next !== null) was.onFailed = next.onFailed;
        return;
      }
      sound.current = next === null ? null : { ...next };
      const current = player.current;
      // Nothing plays, or a preview does: the next player made takes the sound.
      if (current === null || previewOn.current) return;
      const from = current.player.pictureTimeMs ?? time.value ?? at;
      if (from === null) return;
      // A new player from the picture's moment, as it was: paused if it was, on the stream it plays.
      carryPause.current = current.player.paused;
      fillNext.current = filling;
      void begin(from, current.role, note ?? undefined);
      carryPause.current = false;
    },
    changeRole: (next) => {
      // A pick by the viewer sticks: it is the wanted quality now.
      fellBack.current = null;
      const from = time.value ?? at;
      if (from === null) return;
      void begin(from, next);
    },
  };
  const holdFirstPicture = useCallback(() => {
    holdForNext.current = true;
    pictureHold.set(true);
  }, [pictureHold]);
  return { view, videoRef, holdFirstPicture };
}
