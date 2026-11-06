import {
  ChevronLeft,
  ChevronRight,
  Download,
  LoaderCircle,
  Pause,
  Play,
  SkipBack,
  SquareArrowOutUpRight,
  StepBack,
  StepForward,
} from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import { SpeakerButton } from '../../audio/SpeakerButton';
import { useRecordedSound } from '../../audio/useRecordedSound';
import { setVolume } from '../../audio/volume';
import { usePermissions } from '../../api/permissions';
import type { Coverage, DeviceStream, EventHit, StreamRole } from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { Status } from '../../components/Status';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { formatClock } from '../../time/boxTime';
import type { PlaybackState } from '../../video/recordedPlayer';
import { FILL_WORDS } from '../holeFill';
import { liveHref } from '../liveAddress';
import type { LoadedCoverage } from '../nextFootage';
import { usePlayback, useTime } from '../playback';
import { rememberRecordedChoice, wantedRecordedRole } from '../recordedQuality';
import { footageOf, speedText, type PlaybackSpeed } from '../stepping';
import { usePictureHold } from '../usePictureHold';
import { useZoneClock } from '../useZoneClock';
import { MAX_CLIP_MS, useClipDownload } from './clipDownload';
import {
  CLIP_SPEEDS,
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

const STATE_WORDS: Partial<Record<PlaybackState, string>> = {
  idle: 'Loading…',
  loading: 'Loading…',
  nothing: 'No footage at this time.',
  ended: 'End of recording.',
  caughtUp: 'Waiting for footage…',
};

const NO_STREAMS: readonly DeviceStream[] = [];

/** Keys typed into a field are the field's, not the player's. */
function typing(event: KeyboardEvent): boolean {
  const target = event.target as HTMLElement;
  return (
    target.isContentEditable ||
    ['INPUT', 'SELECT', 'TEXTAREA'].includes(target.tagName) ||
    target.getAttribute('role') === 'combobox' ||
    target.getAttribute('role') === 'listbox' ||
    target.getAttribute('role') === 'option'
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
  window: PlayWindow;
  /** Whether the footage can be played; why not is said in its place. */
  access: ResultAccess;
  /** The words of the button that goes to the span's start (the window's without one). */
  startWords: string;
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
}

/**
 * Plays a window of a camera's recording (an event's clip window in Search, a clip of a case),
 * with a scrub bar of the window, play and pause, a frame back and forward, a jump to the span's
 * start, the speed, the quality (Auto plays HQ, and LQ over a hole of HQ, as Playback does), the
 * items either side, the window as an MP4 and the way on to the timeline. A modal on a wide screen,
 * a sheet on a phone, or a pane in the page (`frame="pane"`): one player, three frames. Footage
 * that cannot be played builds no player and says why. Closing (or another item in a pane) stops
 * the player and lets go of it.
 */
export function ClipPlayer(props: ClipPlayerProps & { playerKey: string }) {
  const phone = useMediaQuery(PHONE_QUERY);
  const { playerKey, onClose, title, frame = 'dialog', details, ...rest } = props;
  const body = <PlayerBody key={playerKey} title={title} {...rest} />;
  if (frame === 'pane') {
    return (
      <section className={styles.playerPane} aria-label={title}>
        <h2 className={styles.playerPaneTitle}>{title}</h2>
        {body}
        {details}
      </section>
    );
  }
  return phone ? (
    <BottomSheet title={title} onClose={onClose}>
      {body}
      {details}
    </BottomSheet>
  ) : (
    <Modal title={title} size="wide" onClose={onClose}>
      {body}
      {details}
    </Modal>
  );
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
}: QuickPlayerProps) {
  const { event } = hit;
  const ongoing = event.end === null;
  // An event still going on runs up to now: the window grows each second.
  const [nowMs, setNowMs] = useState(() => Date.now());
  useEffect(() => {
    if (!ongoing) return;
    const timer = setInterval(() => {
      setNowMs(Date.now());
    }, 1000);
    return () => {
      clearInterval(timer);
    };
  }, [ongoing]);
  const window = playWindowOf(clipWindowOf(hit, nowMs));
  return (
    <ClipPlayer
      playerKey={event.id}
      title={cameraName}
      facts={
        <>
          <span>{kindWords(event.kind)}</span>{' '}
          {tag !== null && <span className={styles.source}>· {tag}</span>}
        </>
      }
      cameraId={event.cameraId}
      streams={streams}
      window={window}
      access={accessOf(hit)}
      startWords="Go to the event's start"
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
    />
  );
}

function PlayerBody({
  title,
  facts,
  cameraId,
  streams,
  window: clip,
  access,
  startWords,
  downloadStream,
  tooLongWords,
  neighbours,
}: Omit<ClipPlayerProps, 'onClose' | 'frame' | 'details'>) {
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

  // The coverage of the window, for the holes on the bar and the choice of stream. Asked once:
  // an ongoing event's last part is being recorded, not missing.
  const coverageTo = useRef(clip.toMs);
  const [coverage, setCoverage] = useState<Coverage | null>(null);
  const loaded = useRef<LoadedCoverage | null>(null);
  useEffect(() => {
    if (!playable) return;
    let live = true;
    const toMs = coverageTo.current;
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
  }, [api, playable, cameraId, fromMs]);
  const heldCoverage = useCallback(() => loaded.current, []);

  // The moment asked for: the window's start, then wherever the player is sent.
  const [at, setAt] = useState<number | null>(fromMs);
  const { view, videoRef } = usePlayback({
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
  usePictureHold(holdCanvas, view.pictureHold, videoRef, playable);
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
  const stateWords =
    state === 'unsupported'
      ? (view.detail ?? 'This browser cannot play this recording.')
      : state === 'failed'
        ? (view.detail ?? 'Playback failed.')
        : (STATE_WORDS[state] ?? '');
  const shownMs = dragMs ?? timeMs;

  const seek = (ms: number) => {
    setDragMs(null);
    view.seek(ms);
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
        : busy
          ? 'Preparing the clip…'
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

  const { noun, onPrevious, onNext } = neighbours;
  const onKeyDown = (keyEvent: KeyboardEvent) => {
    if (typing(keyEvent) || keyEvent.ctrlKey || keyEvent.metaKey || keyEvent.altKey) return;
    const actions: Record<string, () => void> = {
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
    const element = root.current;
    if (!element) return;
    const listen = (keyEvent: KeyboardEvent) => {
      keys.current(keyEvent);
    };
    element.addEventListener('keydown', listen);
    return () => {
      element.removeEventListener('keydown', listen);
    };
  }, []);

  const timelineHref = cameraId === null ? null : liveHref(cameraId, Math.round(shownMs));
  const shownRole = view.role;
  const twoQualities = roles.includes('main') && roles.includes('sub');

  return (
    <div className={styles.player} ref={root}>
      {facts !== undefined && <p className={styles.playerFacts}>{facts}</p>}
      {playable ? (
        <div className={styles.playerPicture}>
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
        <ScrubBar
          clip={clip}
          valueMs={shownMs}
          holes={holesIn(clip, coverage === null ? null : footageOf(coverage))}
          onPreview={(ms) => {
            setDragMs(ms);
            view.preview(ms);
          }}
          onSeek={seek}
        />
      )}
      {playable ? (
        <>
          <Status className={styles.message}>
            {`${stateWords}${view.note === null ? '' : ` ${view.note}`}`.trim() || null}
          </Status>
          <p className={styles.playerTime}>
            <time dateTime={new Date(shownMs).toISOString()}>
              {formatClock(shownMs, { seconds: true })}
            </time>
          </p>
        </>
      ) : (
        <p className={styles.message}>{reason}</p>
      )}
      <div className={styles.playerBar} role="toolbar" aria-label="Player">
        <div className={styles.playerGroup}>
          <Button
            variant="primary"
            className={styles.playerIcon}
            disabled={!controls}
            aria-label={controls && !paused ? 'Pause' : 'Play'}
            title={controls && !paused ? 'Pause' : 'Play'}
            onClick={view.togglePause}
          >
            <Icon icon={controls && !paused ? Pause : Play} />
          </Button>
          {/* After play/pause, as on Playback's bar; none where the footage has no sound. */}
          {controls && (
            <SpeakerButton
              sound={sound.tileAudio.sound}
              reason={sound.tileAudio.reason}
              onToggle={sound.tileAudio.toggle}
              size="bar"
              volume={{ value: sound.volume, onChange: setVolume }}
            />
          )}
          <Button
            className={styles.playerIcon}
            disabled={!controls}
            aria-label="Previous frame"
            title="Previous frame (,)"
            onClick={() => {
              stepFrame(-1);
            }}
          >
            <Icon icon={StepBack} />
          </Button>
          <Button
            className={styles.playerIcon}
            disabled={!controls}
            aria-label="Next frame"
            title="Next frame (.)"
            onClick={() => {
              stepFrame(1);
            }}
          >
            <Icon icon={StepForward} />
          </Button>
          <Button
            className={styles.playerIcon}
            disabled={!controls}
            aria-label={startWords}
            title={startWords}
            onClick={() => {
              seek(clip.span?.startMs ?? clip.fromMs);
            }}
          >
            <Icon icon={SkipBack} />
          </Button>
          <div className={styles.playerSpeed} title="Playback speed">
            <Select
              label="Playback speed"
              hideLabel
              disabled={!controls}
              value={String(speed)}
              options={CLIP_SPEEDS.map((each) => ({ value: String(each), label: speedText(each) }))}
              onChange={(change) => {
                setSpeed(Number(change.target.value));
              }}
            />
          </div>
          {playable && twoQualities && (
            <SegmentedControl
              label="Picture quality"
              variant="track"
              options={[
                { value: 'sub', label: 'LQ', ariaLabel: 'Low quality (sub stream)' },
                { value: 'main', label: 'HQ', ariaLabel: 'High quality (main stream)' },
              ]}
              value={shownRole}
              onChange={setQuality}
            />
          )}
        </div>
        <div className={styles.playerGroup}>
          <Button
            className={styles.playerIcon}
            disabled={onPrevious === null}
            aria-label={`Previous ${noun}`}
            title={`Previous ${noun}${neighbours.previousWords ?? ''} ([)`}
            onClick={() => {
              onPrevious?.();
            }}
          >
            <Icon icon={ChevronLeft} />
          </Button>
          <Button
            className={styles.playerIcon}
            disabled={onNext === null}
            aria-label={`Next ${noun}`}
            title={`Next ${noun}${neighbours.nextWords ?? ''} (])`}
            onClick={() => {
              onNext?.();
            }}
          >
            <Icon icon={ChevronRight} />
          </Button>
          {/* A disabled button gets no hover: the tooltip sits on its wrapper. */}
          <span className={styles.playerTip} title={downloadTitle}>
            <Button
              className={styles.playerIcon}
              disabled={!mayDownload}
              aria-label={busy ? 'Preparing the clip' : 'Download clip'}
              aria-busy={busy || undefined}
              onClick={startDownload}
            >
              <Icon
                icon={busy ? LoaderCircle : Download}
                className={busy ? styles.spinning : undefined}
              />
            </Button>
          </span>
          {playable && timelineHref !== null && (
            <a
              className={styles.playerIconLink}
              href={timelineHref}
              aria-label="Open in timeline"
              title="Open in the full timeline here"
            >
              <Icon icon={SquareArrowOutUpRight} />
            </a>
          )}
        </div>
      </div>
      <Status className={styles.message}>
        {download.state.kind === 'failed' ? download.state.words : null}
      </Status>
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
