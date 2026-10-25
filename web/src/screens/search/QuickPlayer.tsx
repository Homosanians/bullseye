import { Pause, Play, RotateCcw, RotateCw } from 'lucide-react';
import { useContext, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { EventHit } from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Modal } from '../../components/Modal';
import { Status } from '../../components/Status';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { formatClock } from '../../time/boxTime';
import { FetchBytesContext } from '../../video/context';
import { RecordedPlayer, type PlaybackState } from '../../video/recordedPlayer';
import { sessionLost } from '../../api/sessionLost';
import { liveHref } from '../liveAddress';
import { nextFootageOf } from '../nextFootage';
import { PREROLL_MS, accessOf, kindWords, whyNoPlay } from './searchWords';
import styles from './search.module.css';

const STEP_MS = 10_000;

const STATE_WORDS: Partial<Record<PlaybackState, string>> = {
  idle: 'Loading…',
  loading: 'Loading…',
  nothing: 'There is no footage at this moment.',
  ended: 'End of the recording.',
  caughtUp: 'Waiting for more of the recording…',
};

export interface QuickPlayerProps {
  hit: EventHit;
  cameraName: string;
  /** After the kind: "Camera status" or "Server"; null for the camera's alarms. */
  tag: string | null;
  onClose: () => void;
}

/**
 * Plays a result: the sub stream from five seconds before the event, with play and pause, 10 s
 * back and forward and the time, and the way on to the timeline. A modal on a wide screen, a
 * sheet on a phone. A result that cannot be played (retention removed it, or the user may watch
 * the camera live only) builds no player and says why. Closing stops the player and lets go of it.
 */
export function QuickPlayer({ hit, cameraName, tag, onClose }: QuickPlayerProps) {
  const phone = useMediaQuery(PHONE_QUERY);
  const title = cameraName;
  const body = <PlayerBody hit={hit} cameraName={cameraName} tag={tag} />;
  return phone ? (
    <BottomSheet title={title} onClose={onClose}>
      {body}
    </BottomSheet>
  ) : (
    <Modal title={title} size="wide" onClose={onClose}>
      {body}
    </Modal>
  );
}

function PlayerBody({
  hit,
  cameraName,
  tag,
}: {
  hit: EventHit;
  cameraName: string;
  tag: string | null;
}) {
  const api = useApi();
  const fetchBytes = useContext(FetchBytesContext);
  const { event } = hit;
  const access = accessOf(hit);
  const playable = access === 'play';
  const cameraId = event.cameraId;
  const startMs = Date.parse(event.start);
  const fromMs = startMs - PREROLL_MS;

  const video = useRef<HTMLVideoElement>(null);
  const player = useRef<RecordedPlayer | null>(null);
  const [state, setState] = useState<{ state: PlaybackState; detail?: string }>({
    state: 'loading',
  });
  const [timeMs, setTimeMs] = useState(fromMs);
  const timeRef = useRef(fromMs);
  const [note, setNote] = useState<string | null>(null);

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
            ? `There was no footage at that moment: playing from ${formatClock(told.atMs, { seconds: true })}.`
            : 'A part of the recording was skipped.',
        );
      },
      onSessionLost: () => {
        sessionLost.raise();
      },
    });
    player.current = made;
    void made.seek(fromMs);
    return () => {
      live = false;
      player.current = null;
      made.stop();
    };
  }, [api, fetchBytes, playable, cameraId, fromMs]);

  const reason = whyNoPlay(access);
  const paused = state.state === 'paused';
  // A recording this browser cannot play, or that failed, has nothing to pause or step through.
  const dead = state.state === 'unsupported' || state.state === 'failed';
  const stateWords =
    state.state === 'unsupported'
      ? (state.detail ?? 'This browser cannot play this recording.')
      : state.state === 'failed'
        ? (state.detail ?? 'The recording could not be played.')
        : (STATE_WORDS[state.state] ?? '');
  const jump = (by: number) => {
    void player.current?.seek(timeRef.current + by);
  };

  return (
    <div className={styles.player}>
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
      {playable ? (
        <>
          <Status className={styles.message}>
            {`${stateWords}${note === null ? '' : ` ${note}`}`.trim() || null}
          </Status>
          <p className={styles.playerTime}>
            <time dateTime={new Date(timeMs).toISOString()}>
              {formatClock(timeMs, { seconds: true })}
            </time>
          </p>
        </>
      ) : (
        <p className={styles.message}>{reason}</p>
      )}
      <div className={styles.playerControls}>
        <Button
          className={styles.playerButton}
          disabled={!playable || dead}
          onClick={() => {
            jump(-STEP_MS);
          }}
        >
          <Icon icon={RotateCcw} />
          <span className="sr-only">Back 10 seconds</span>
          <span aria-hidden="true">10 s</span>
        </Button>
        <Button
          variant="primary"
          className={styles.playerButton}
          disabled={!playable || dead}
          onClick={() => {
            if (paused) player.current?.resume();
            else player.current?.pause();
          }}
        >
          <Icon icon={playable && !paused ? Pause : Play} />
          {playable && !paused ? 'Pause' : 'Play'}
        </Button>
        <Button
          className={styles.playerButton}
          disabled={!playable || dead}
          onClick={() => {
            jump(STEP_MS);
          }}
        >
          <Icon icon={RotateCw} />
          <span className="sr-only">Forward 10 seconds</span>
          <span aria-hidden="true">10 s</span>
        </Button>
      </div>
      <div className={styles.playerLinks}>
        {playable && cameraId !== null && (
          <a className={styles.playerLink} href={liveHref(cameraId, fromMs)}>
            Open in timeline
          </a>
        )}
        {access === 'live-only' && cameraId !== null && (
          <a className={styles.playerLink} href={liveHref(cameraId)}>
            Go to live
          </a>
        )}
      </div>
    </div>
  );
}
