import { Cctv, Download, Pause, Play, RotateCcw } from 'lucide-react';
import { useContext, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, type ShareClient } from '../api/client';
import { ShareClientContext } from '../api/context';
import {
  PROBLEM_SHARE_NOT_VALID,
  PROBLEM_SHARE_VIEWERS_FULL,
  type RecordedSegment,
  type SharedCase as SharedCaseModel,
  type SharedClip,
} from '../api/types';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { usePictureBusy } from '../components/PictureBusy';
import { replaceAddress } from '../navigation';
import { FetchBytesContext } from '../video/context';
import { fetchWhole, RecordedPlayer, type PlaybackState } from '../video/recordedPlayer';
import { formatMoment, formatSpan } from './cases/caseText';
import { ScrubBar } from './search/ScrubBar';
import { PrivacyMaskLayer } from '../video/PrivacyMaskLayer';
import styles from './screens.module.css';

const NOT_VALID = 'This link has expired or was withdrawn.';
const VIEWERS_FULL = 'This link has already been opened on as many devices as it allows.';
const CANNOT_SHOW = 'This case cannot be shown right now.';

/** What the page says when the box refuses or cannot be reached. */
function refusalWords(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.problem.type === PROBLEM_SHARE_NOT_VALID) return NOT_VALID;
    if (error.problem.type === PROBLEM_SHARE_VIEWERS_FULL) return VIEWERS_FULL;
  }
  return CANNOT_SHOW;
}

/** The token of `#/share/<token>`; empty when the address has none or a mangled one. */
function tokenOf(hash: string): string {
  const parts = hash.replace(/^#\/?/, '').split('?')[0]?.split('/') ?? [];
  if (parts[0] !== 'share') return '';
  try {
    return decodeURIComponent(parts[1] ?? '');
  } catch {
    // A link cut or garbled in transit ("%E0%A4%A"): no token, so the link does not work.
    return '';
  }
}

type Opened =
  | { state: 'loading' }
  | { state: 'refused'; words: string }
  | { state: 'open'; found: SharedCaseModel };

/** The browser goes to the download's address; the file arrives and the page stays. */
function followLink(url: string): void {
  window.location.assign(url);
}

export interface SharedCaseProps {
  /** Follows the download's ticket; the browser's own navigation by default. */
  follow?: (url: string) => void;
}

/**
 * The page behind a share link (`#/share/<token>`), for someone with no account: a slim header,
 * the case, its clips and a player, and "Download all". Nothing of the signed-in app is mounted.
 *
 * The token is read from the address once, kept in this page's memory and taken out of the
 * address bar; it goes to the box only in the `X-Bullseye-Share` header. The case is asked for
 * first, and nothing else until it answers: that answer sets the viewer cookie by which the box
 * knows this browser again, so parallel first calls would take two of the link's device places.
 */
export function SharedCase({ follow = followLink }: SharedCaseProps) {
  const makeClient = useContext(ShareClientContext);
  const [share] = useState<ShareClient | null>(() => {
    const token = tokenOf(window.location.hash);
    return token === '' ? null : makeClient(token);
  });
  const [opened, setOpened] = useState<Opened>(
    share === null ? { state: 'refused', words: NOT_VALID } : { state: 'loading' },
  );
  /** The one request for the case: kept across a remount, so it is never sent twice. */
  const opening = useRef<Promise<SharedCaseModel> | null>(null);

  useEffect(() => {
    // The token has been read: the address keeps only the page.
    replaceAddress('#/share');
    if (share === null) return;
    let alive = true;
    opening.current ??= share.getSharedCase();
    opening.current.then(
      (found) => {
        if (alive) setOpened({ state: 'open', found });
      },
      (error: unknown) => {
        if (alive) setOpened({ state: 'refused', words: refusalWords(error) });
      },
    );
    return () => {
      alive = false;
    };
  }, [share]);

  return (
    <div className={styles.sharedPage}>
      <header className={styles.sharedHeader}>
        <span className={styles.sharedBrand}>Bullseye</span>
        <span className={styles.sharedKind}>Shared case</span>
      </header>
      <main className={styles.sharedMain}>
        <section
          aria-label="Shared case"
          className={styles.sharedBody}
          aria-busy={opened.state === 'loading' || undefined}
        >
          {opened.state === 'refused' && (
            <Callout tone="warning" className={styles.sharedRefused}>
              {opened.words}
            </Callout>
          )}
          {opened.state === 'open' && share !== null && (
            <OpenCase share={share} found={opened.found} follow={follow} />
          )}
        </section>
      </main>
    </div>
  );
}

function OpenCase({
  share,
  found,
  follow,
}: {
  share: ShareClient;
  found: SharedCaseModel;
  follow: (url: string) => void;
}) {
  const { t } = useTranslation('core');
  const [selected, setSelected] = useState<{ id: string; play: boolean } | null>(() => {
    const first = found.clips[0];
    return first === undefined ? null : { id: first.id, play: false };
  });
  const [download, setDownload] = useState<{ busy: boolean; words: string | null }>({
    busy: false,
    words: null,
  });
  const clip = found.clips.find((each) => each.id === selected?.id);

  function startDownload() {
    if (download.busy) return;
    setDownload({ busy: true, words: null });
    share.requestSharedDownload().then(
      (url) => {
        setDownload({ busy: false, words: null });
        follow(url);
      },
      (error: unknown) => {
        setDownload({ busy: false, words: refusalWords(error) });
      },
    );
  }

  return (
    <>
      <div className={styles.sharedIntro}>
        <h1 className={styles.sharedTitle}>{found.title}</h1>
        {found.summary !== '' && <p className={styles.sharedSummary}>{found.summary}</p>}
        <p className={styles.sharedExpiry}>
          This link works until {formatMoment(found.expiresAt)}.
        </p>
        <div className={styles.sharedActions}>
          <Button
            variant="primary"
            onClick={startDownload}
            disabled={download.busy || found.clips.length === 0}
            aria-busy={download.busy || undefined}
          >
            <Icon icon={Download} size="sm" /> Download all
          </Button>
          <Status className={styles.sharedMessage}>{download.words}</Status>
        </div>
      </div>
      {found.clips.length === 0 ? (
        <p className={styles.sharedEmpty}>This case holds no clips.</p>
      ) : (
        <div className={styles.sharedColumns}>
          <div className={styles.sharedStage}>
            {clip !== undefined &&
              ((clip.privacyMasks?.length ?? 0) > 0 ? (
                // The box does not play a clip with a privacy mask to a share: the download has it
                // burned in.
                <p className={styles.sharedEmpty} data-testid="shared-masked">
                  {t('zones.privacyShared')}
                </p>
              ) : (
                <SharedPlayer
                  key={`${clip.id}-${String(selected?.play)}`}
                  share={share}
                  clip={clip}
                  autoplay={selected?.play === true}
                />
              ))}
          </div>
          <ol className={styles.sharedClips} aria-label="Clips">
            {found.clips.map((each) => (
              <li key={each.id}>
                <button
                  type="button"
                  className={styles.sharedClip}
                  aria-current={each.id === clip?.id ? 'true' : undefined}
                  onClick={() => {
                    setSelected({ id: each.id, play: true });
                  }}
                >
                  {/* The visible text is the name: camera, length, time and note, after "Play". */}
                  <span className="sr-only">Play </span>
                  <span className={styles.sharedClipHead}>
                    <span className={styles.sharedClipCamera}>
                      <Icon icon={Cctv} size="sm" />
                      {each.cameraName}
                    </span>
                    <span className={styles.sharedClipSpan}>
                      {formatSpan(each.start, each.end)}
                    </span>
                  </span>
                  <time className={styles.sharedClipTime} dateTime={each.start}>
                    {formatMoment(each.start)}
                  </time>
                  {each.note !== '' && <span className={styles.sharedClipNote}>{each.note}</span>}
                </button>
              </li>
            ))}
          </ol>
        </div>
      )}
    </>
  );
}

/** What the player says. A wait says nothing: the spinner over the last frame (README rule 24). */
const STATE_WORDS: Partial<Record<PlaybackState, string>> = {
  nothing: 'No footage in this clip.',
  ended: 'End of the clip.',
  unsupported: 'This browser cannot play this recording.',
};

/**
 * The states that wait for the box: the busy spinner over the last frame (`usePictureBusy`).
 * Never on the play button: a playback toggle always answers.
 */
const WAITING_STATES: ReadonlySet<PlaybackState> = new Set(['idle', 'loading', 'caughtUp']);

/** "1:05": a place in a clip, from its start. */
function clipClock(ms: number): string {
  const seconds = Math.max(0, Math.floor(ms / 1000));
  const minutes = Math.floor(seconds / 60);
  return `${minutes.toString()}:${(seconds % 60).toString().padStart(2, '0')}`;
}

/**
 * Plays one clip from its start to its end with the recorded player. The segments are the
 * share's, listed once; every file is fetched with the share's header.
 */
function SharedPlayer({
  share,
  clip,
  autoplay,
}: {
  share: ShareClient;
  clip: SharedClip;
  autoplay: boolean;
}) {
  const fetchBytes = useContext(FetchBytesContext);
  const videoRef = useRef<HTMLVideoElement>(null);
  const playerRef = useRef<RecordedPlayer | null>(null);
  const startMs = Date.parse(clip.start);
  const endMs = Date.parse(clip.end);
  const [shown, setShown] = useState<{ state: PlaybackState; detail?: string }>({
    state: 'idle',
  });
  const [paused, setPaused] = useState(!autoplay);
  const [atEnd, setAtEnd] = useState(false);
  const [timeMs, setTimeMs] = useState(startMs);
  const [dragMs, setDragMs] = useState<number | null>(null);

  useEffect(() => {
    const video = videoRef.current;
    if (!video) return;
    let listed: Promise<RecordedSegment[]> | null = null;
    const created: RecordedPlayer = new RecordedPlayer({
      video,
      segments: async (fromMs, toMs) => {
        listed ??= share.listSharedSegments(clip.id).catch((error: unknown) => {
          listed = null;
          throw error;
        });
        const all = await listed;
        return all.filter((segment) => {
          const from = Date.parse(segment.start);
          return from < Math.min(toMs, endMs) && from + segment.durationMs > fromMs;
        });
      },
      url: (segment) => share.sharedSegmentUrl(clip.id, segment.start),
      fetchBytes: (url, init) =>
        (fetchBytes ?? fetchWhole)(url, { ...init, headers: share.headers }),
      onState: (state, detail) => {
        if (playerRef.current !== created) return;
        setShown({ state, detail });
        if (state === 'paused' || state === 'playing') setPaused(state === 'paused');
        if (state === 'ended') {
          setAtEnd(true);
          setPaused(true);
        }
      },
      onTime: (at) => {
        if (playerRef.current !== created) return;
        if (at >= endMs) {
          // The clip ends here, though the recording goes on.
          created.pause();
          setAtEnd(true);
          setTimeMs(endMs);
          return;
        }
        setTimeMs(at);
      },
    });
    playerRef.current = created;
    if (!autoplay) created.pause();
    void created.seek(startMs);
    return () => {
      playerRef.current = null;
      created.stop();
    };
  }, [share, clip.id, startMs, endMs, autoplay, fetchBytes]);

  function toggle() {
    const player = playerRef.current;
    if (!player) return;
    if (atEnd) {
      setAtEnd(false);
      setPaused(false);
      player.resume();
      void player.seek(startMs);
    } else if (player.paused) {
      player.resume();
      setPaused(false);
    } else {
      player.pause();
      setPaused(true);
    }
  }

  const words =
    shown.state === 'failed'
      ? (shown.detail ?? 'This clip cannot be played.')
      : atEnd
        ? 'End of the clip.'
        : (STATE_WORDS[shown.state] ?? null);
  const shownMs = dragMs ?? timeMs;
  const pictureBusy = usePictureBusy(!atEnd && WAITING_STATES.has(shown.state));
  const title = `${clip.cameraName}, ${formatMoment(clip.start)}`;

  return (
    <div className={styles.sharedPlayer}>
      <div className={styles.sharedPicture} aria-busy={pictureBusy.busy || undefined}>
        <video
          ref={videoRef}
          className={styles.sharedVideo}
          aria-label={`Recording of ${title}`}
          muted
          playsInline
          disableRemotePlayback
        />
        {/* The camera's privacy masks, which the share answers with the clip. */}
        <PrivacyMaskLayer masks={clip.privacyMasks ?? []} />
        {pictureBusy.mark}
      </div>
      <div className={styles.sharedScrub}>
        <ScrubBar
          clip={{ fromMs: startMs, toMs: endMs, span: null }}
          valueMs={shownMs}
          holes={[]}
          onPreview={(ms) => {
            setDragMs(ms);
            void playerRef.current?.previewSeek(ms);
          }}
          onSeek={(ms) => {
            setDragMs(null);
            setAtEnd(false);
            void playerRef.current?.seek(Math.min(ms, endMs - 1));
          }}
        />
      </div>
      <div className={styles.sharedBar}>
        <Button
          variant="secondary"
          onClick={toggle}
          aria-label={atEnd ? 'Play again' : paused ? 'Play' : 'Pause'}
        >
          <Icon icon={atEnd ? RotateCcw : paused ? Play : Pause} size="sm" />
        </Button>
        <span className={styles.sharedClock}>
          {clipClock(shownMs - startMs)} / {clipClock(endMs - startMs)}
        </span>
        <span className={styles.sharedPlaying}>{title}</span>
      </div>
      <Status className={styles.sharedMessage}>{words}</Status>
    </div>
  );
}
