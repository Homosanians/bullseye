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
import { useContext, useEffect, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { EventHit } from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Select } from '../../components/Select';
import { Status } from '../../components/Status';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { formatClock } from '../../time/boxTime';
import type { Span } from '../../video/playbackSchedule';
import { FetchBytesContext } from '../../video/context';
import { RecordedPlayer, type PlaybackState } from '../../video/recordedPlayer';
import { sessionLost } from '../../api/sessionLost';
import { liveHref } from '../liveAddress';
import { nextFootageOf } from '../nextFootage';
import { footageOf, frameDurationMs, speedText } from '../stepping';
import { CLIP_SPEEDS, clipWindowOf, holesIn, readClipSpeed, writeClipSpeed } from './clipWindow';
import { ScrubBar } from './ScrubBar';
import { accessOf, kindWords, whyNoPlay } from './searchWords';
import styles from './search.module.css';

/** The longest clip the server makes (`ClipApi.MaxSpan`). */
const MAX_CLIP_MS = 30 * 60_000;

/** How long the words of a failed download stay. */
const FAILED_WORDS_MS = 6000;

const STATE_WORDS: Partial<Record<PlaybackState, string>> = {
  idle: 'Loading…',
  loading: 'Loading…',
  nothing: 'No footage at this time.',
  ended: 'End of recording.',
  caughtUp: 'Waiting for footage…',
};

export interface QuickPlayerProps {
  hit: EventHit;
  cameraName: string;
  /** After the kind: the group of a Bullseye detection ("Bullseye motion"); null for the camera's. */
  tag: string | null;
  /** The sub stream's frame rate as the box measured it: one frame step. Null: 40 ms. */
  frameRate?: number | null;
  /** The result below this one in the list (older), and the one above it (newer). */
  previous?: EventHit | null;
  next?: EventHit | null;
  /** Opens another result in this player. */
  onGo?: (hit: EventHit) => void;
  onClose: () => void;
}

/**
 * Plays a result: the sub stream of the clip window (the camera's pre-roll before the event to
 * its post-roll after), with a scrub bar of the window, play and pause, a frame back and forward,
 * a jump to the event's start, the speed, the results either side, the clip as an MP4 and the way
 * on to the timeline. A modal on a wide screen, a sheet on a phone. A result that cannot be played
 * (retention removed it, or the user may watch the camera live only) builds no player and says
 * why. Closing stops the player and lets go of it.
 */
export function QuickPlayer({
  hit,
  cameraName,
  tag,
  frameRate = null,
  previous = null,
  next = null,
  onGo,
  onClose,
}: QuickPlayerProps) {
  const phone = useMediaQuery(PHONE_QUERY);
  const body = (
    <PlayerBody
      key={hit.event.id}
      hit={hit}
      cameraName={cameraName}
      tag={tag}
      frameRate={frameRate}
      previous={previous}
      next={next}
      onGo={onGo}
    />
  );
  return phone ? (
    <BottomSheet title={cameraName} onClose={onClose}>
      {body}
    </BottomSheet>
  ) : (
    <Modal title={cameraName} size="wide" onClose={onClose}>
      {body}
    </Modal>
  );
}

type DownloadState = { kind: 'idle' } | { kind: 'busy' } | { kind: 'failed'; words: string };

function downloadWords(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 403) return 'You may not download footage of this camera.';
    if (error.status === 404) return 'No footage was kept of this clip.';
    if (error.status === 429) return 'Another download is under way. Try again when it ends.';
    if (error.status === 422) return 'The server will not make a clip of this span.';
  }
  return 'The clip could not be downloaded. Try again.';
}

/** Saves a file the browser holds, as a link with `download` does. */
function save(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  document.body.append(link);
  link.click();
  link.remove();
  // The browser has taken the file once the click is handled.
  setTimeout(() => {
    URL.revokeObjectURL(url);
  }, 1000);
}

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

function PlayerBody({
  hit,
  cameraName,
  tag,
  frameRate,
  previous,
  next,
  onGo,
}: {
  hit: EventHit;
  cameraName: string;
  tag: string | null;
  frameRate: number | null;
  previous: EventHit | null;
  next: EventHit | null;
  onGo: ((hit: EventHit) => void) | undefined;
}) {
  const api = useApi();
  const { has } = usePermissions();
  const fetchBytes = useContext(FetchBytesContext);
  const { event } = hit;
  const access = accessOf(hit);
  const playable = access === 'play';
  const cameraId = event.cameraId;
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
  const clip = clipWindowOf(hit, nowMs);
  const fromMs = clip.fromMs;

  const video = useRef<HTMLVideoElement>(null);
  const player = useRef<RecordedPlayer | null>(null);
  const [state, setState] = useState<{ state: PlaybackState; detail?: string }>({
    state: 'loading',
  });
  const [timeMs, setTimeMs] = useState(fromMs);
  const timeRef = useRef(fromMs);
  const [dragMs, setDragMs] = useState<number | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [speed, setSpeedState] = useState(readClipSpeed);
  const speedRef = useRef(speed);
  const [footage, setFootage] = useState<Span[] | null>(null);
  const [download, setDownload] = useState<DownloadState>({ kind: 'idle' });
  // The download under way. The body is keyed by the event, so closing the player and going to
  // another event both unmount it, and the request is abandoned.
  const downloading = useRef<AbortController | null>(null);
  useEffect(
    () => () => {
      downloading.current?.abort();
    },
    [],
  );
  // A failed download's words stay a while, then go.
  useEffect(() => {
    if (download.kind !== 'failed') return;
    const timer = setTimeout(() => {
      setDownload({ kind: 'idle' });
    }, FAILED_WORDS_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [download]);

  useEffect(() => {
    const element = video.current;
    if (!playable || cameraId === null || !element) return;
    let live = true;
    const made = new RecordedPlayer({
      video: element,
      segments: (from, to) =>
        api.listSegments(cameraId, {
          stream: 'sub',
          from: new Date(from).toISOString(),
          to: new Date(to).toISOString(),
        }),
      nextFootage: nextFootageOf(api, cameraId, 'sub', () => null),
      url: (segment) => api.segmentUrl(cameraId, 'sub', segment.start),
      fetchBytes,
      onState: (next, detail) => {
        if (live) setState({ state: next, ...(detail === undefined ? {} : { detail }) });
      },
      onTime: (ms) => {
        if (!live) return;
        timeRef.current = ms;
        setTimeMs(ms);
      },
      onNote: (told) => {
        if (!live) return;
        setNote(
          told.kind === 'later'
            ? `No footage at the event time. Playing from ${formatClock(told.atMs, { seconds: true })}.`
            : 'Skipped a gap in the recording.',
        );
      },
      onSessionLost: () => {
        sessionLost.raise();
      },
    });
    player.current = made;
    if (speedRef.current !== 1) made.setRate(speedRef.current);
    void made.seek(fromMs);
    return () => {
      live = false;
      player.current = null;
      made.stop();
    };
  }, [api, fetchBytes, playable, cameraId, fromMs]);

  // The holes of the recording in the window, as the timeline draws them. Asked once: an
  // ongoing event's last part is being recorded, not missing.
  const coverageTo = useRef(clip.toMs);
  useEffect(() => {
    if (!playable || cameraId === null) return;
    let live = true;
    api
      .getCoverage(cameraId, {
        from: new Date(fromMs).toISOString(),
        to: new Date(coverageTo.current).toISOString(),
      })
      .then(
        (coverage) => {
          if (live) setFootage(footageOf(coverage));
        },
        () => undefined,
      );
    return () => {
      live = false;
    };
  }, [api, playable, cameraId, fromMs]);

  const reason = whyNoPlay(access);
  const paused = state.state === 'paused';
  // A recording this browser cannot play, or that failed, has nothing to pause or step through.
  const dead = state.state === 'unsupported' || state.state === 'failed';
  const controls = playable && !dead;
  const stateWords =
    state.state === 'unsupported'
      ? (state.detail ?? 'This browser cannot play this recording.')
      : state.state === 'failed'
        ? (state.detail ?? 'Playback failed.')
        : (STATE_WORDS[state.state] ?? '');
  const shownMs = dragMs ?? timeMs;

  const seek = (ms: number) => {
    setDragMs(null);
    // The bar moves at once; the picture follows when it has the frame.
    timeRef.current = ms;
    setTimeMs(ms);
    void player.current?.seek(ms);
  };
  const frame = frameDurationMs(frameRate, null);
  const stepFrame = (direction: -1 | 1) => {
    const current = player.current;
    if (!controls || !current) return;
    // A frame is looked at, not played through: pause first, then land on it.
    if (!current.paused) current.pause();
    const from = current.pictureTimeMs ?? timeRef.current;
    seek(from + direction * frame);
  };
  const setSpeed = (value: number) => {
    speedRef.current = value;
    setSpeedState(value);
    writeClipSpeed(value);
    player.current?.setRate(value);
  };
  const go = (to: EventHit | null) => {
    if (to !== null) onGo?.(to);
  };

  // The server makes a clip of at most 30 minutes; a longer span (a long event) belongs in a case.
  const tooLong = clip.toMs - clip.fromMs > MAX_CLIP_MS;
  const mayDownload = playable && cameraId !== null && has('playbackDownload') && !tooLong;
  const downloadTitle = !playable
    ? (reason ?? 'There is no footage to download.')
    : !has('playbackDownload')
      ? 'You may not download footage of this camera.'
      : tooLong
        ? 'A clip is at most 30 minutes long. Add a longer span to a case and download the case.'
        : download.kind === 'busy'
          ? 'Preparing the clip…'
          : 'Download the clip as MP4';
  const startDownload = () => {
    if (!mayDownload || download.kind === 'busy') return;
    setDownload({ kind: 'busy' });
    const controller = new AbortController();
    downloading.current = controller;
    api
      .downloadClip(
        cameraId,
        {
          from: new Date(clip.fromMs).toISOString(),
          to: new Date(clip.toMs).toISOString(),
        },
        controller.signal,
      )
      .then(
        ({ blob, fileName }) => {
          // Closed, or moved to another event, while the server prepared it: nothing is saved.
          if (controller.signal.aborted) return;
          downloading.current = null;
          save(blob, fileName);
          setDownload({ kind: 'idle' });
        },
        (error: unknown) => {
          if (controller.signal.aborted) return;
          downloading.current = null;
          setDownload({ kind: 'failed', words: downloadWords(error) });
        },
      );
  };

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
        go(previous);
      },
      ']': () => {
        go(next);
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

  return (
    <div className={styles.player} ref={root}>
      <p className={styles.playerFacts}>
        <span>{kindWords(event.kind)}</span>{' '}
        {tag !== null && <span className={styles.source}>· {tag}</span>}
      </p>
      {playable ? (
        <video
          ref={video}
          className={styles.playerVideo}
          aria-label={`Recording of ${cameraName}`}
          muted
          playsInline
          disableRemotePlayback
        />
      ) : (
        <div className={styles.playerNone} />
      )}
      {/* The bar works even where this browser cannot play: it still picks the moment the timeline opens at. */}
      {playable && (
        <ScrubBar
          clip={clip}
          valueMs={shownMs}
          holes={holesIn(clip, footage)}
          onPreview={(ms) => {
            setDragMs(ms);
            void player.current?.previewSeek(ms);
          }}
          onSeek={seek}
        />
      )}
      {playable ? (
        <>
          <Status className={styles.message}>
            {`${stateWords}${note === null ? '' : ` ${note}`}`.trim() || null}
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
            onClick={() => {
              if (paused) player.current?.resume();
              else player.current?.pause();
            }}
          >
            <Icon icon={controls && !paused ? Pause : Play} />
          </Button>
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
            aria-label="Go to the event's start"
            title="Go to the event's start"
            onClick={() => {
              seek(clip.eventStartMs);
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
        </div>
        <div className={styles.playerGroup}>
          <Button
            className={styles.playerIcon}
            disabled={previous === null}
            aria-label="Previous event"
            title="Previous event, older ([)"
            onClick={() => {
              go(previous);
            }}
          >
            <Icon icon={ChevronLeft} />
          </Button>
          <Button
            className={styles.playerIcon}
            disabled={next === null}
            aria-label="Next event"
            title="Next event, newer (])"
            onClick={() => {
              go(next);
            }}
          >
            <Icon icon={ChevronRight} />
          </Button>
          {/* A disabled button gets no hover: the tooltip sits on its wrapper. */}
          <span className={styles.playerTip} title={downloadTitle}>
            <Button
              className={styles.playerIcon}
              disabled={!mayDownload}
              aria-label={download.kind === 'busy' ? 'Preparing the clip' : 'Download clip'}
              aria-busy={download.kind === 'busy' || undefined}
              onClick={startDownload}
            >
              <Icon
                icon={download.kind === 'busy' ? LoaderCircle : Download}
                className={download.kind === 'busy' ? styles.spinning : undefined}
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
        {download.kind === 'failed' ? download.words : null}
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
