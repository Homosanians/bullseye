import { useCallback, useEffect, useRef, useState } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { ApiError, DownloadBrokenError, NetworkError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  PROBLEM_MEDIA_UNAVAILABLE,
  PROBLEM_NOT_FOUND,
  PROBLEM_RECORDINGS_INDEXING,
  PROBLEM_TOO_MANY_RECORDINGS,
  PROBLEM_VALIDATION,
  type StreamRole,
} from '../../api/types';
import { isIndexingProblem } from '../recordingsIndexing';

/*
 * The download of one span of a camera as an MP4 (`GET devices/{id}/clip`), shared by the event
 * player, the case's clips and the timeline's clip range: busy while the server makes the file,
 * abandoned when the screen that asked goes away, and a failure said in words for a while.
 */

/** The longest clip the server makes (`ClipApi.MaxSpan`). */
export const MAX_CLIP_MS = 30 * 60_000;

/** How long the words of a failed download stay. */
const FAILED_WORDS_MS = 6000;

/**
 * How long a download waits, busy, for the recorder to finish indexing its recordings after a
 * restart (503 recordings-indexing, which the clip route answers until the index is whole: about two
 * minutes on a full volume, more while the disks are busy) before it gives up and says so.
 */
export const INDEXING_WAIT_MS = 5 * 60_000;

/** The wait between asks while the recordings are indexed, when the answer names none. */
const INDEXING_RETRY_MS = 10_000;

export type DownloadState =
  | { kind: 'idle' }
  | { kind: 'busy' }
  | { kind: 'failed'; words: string }
  /** Saved, but in the other quality than the one asked for: the words say which. */
  | { kind: 'fellBack'; words: string };

/** The result line of a download: why it failed, or that it came in the other quality. */
export function downloadNote(state: DownloadState): string | null {
  return state.kind === 'failed' || state.kind === 'fellBack' ? state.words : null;
}

/** The problems `GET devices/{id}/clip` answers with (ClipApi), whose words the user may read. */
const CLIP_PROBLEMS: ReadonlySet<string> = new Set([
  PROBLEM_MEDIA_UNAVAILABLE,
  PROBLEM_RECORDINGS_INDEXING,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  PROBLEM_TOO_MANY_RECORDINGS,
]);

/**
 * Why a download failed, in words: the refusals the UI knows in its own words, the other typed answers
 * of the clip route in the box's (its problem's detail, else its title), and apart from those a box that did
 * not answer and a download that broke off once it had begun.
 */
export function downloadWords(error: unknown, t: TFunction): string {
  if (error instanceof ApiError) {
    if (error.status === 403) return t('clipDownload.forbidden');
    if (error.status === 404) return t('clipDownload.noFootage');
    if (error.status === 429) return t('clipDownload.busy');
    if (error.status === 422) return t('clipDownload.refused');
    // Only the typed answers the clip route gives are in words meant for the user; an uncaught
    // failure's detail is a trace id, and a proxy's error page has no words of the box at all.
    if (CLIP_PROBLEMS.has(error.problem.type)) {
      const reason = error.problem.detail ?? error.problem.title;
      if (reason.trim() !== '') return reason;
    }
  }
  if (error instanceof NetworkError) return t('clipDownload.noAnswer');
  if (error instanceof DownloadBrokenError) return t('clipDownload.brokeOff');
  return t('clipDownload.failed');
}

/** Resolves after `ms`, or at once when `signal` aborts. */
function pause(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const timer = setTimeout(done, ms);
    signal.addEventListener('abort', done, { once: true });
    function done() {
      clearTimeout(timer);
      signal.removeEventListener('abort', done);
      resolve();
    }
  });
}

/** Saves a file the browser holds, as a link with `download` does. */
export function saveFile(blob: Blob, fileName: string): void {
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

export interface ClipRequest {
  cameraId: string;
  fromMs: number;
  toMs: number;
  /** Omitted: main where it has footage of the span, else sub (the server's choice). */
  stream?: StreamRole;
}

/**
 * One download at a time: `start` asks for the file and saves it, `cancel` (or the caller going
 * away) abandons it, and nothing is saved from an abandoned one.
 */
export function useClipDownload(): {
  state: DownloadState;
  start: (request: ClipRequest) => void;
  cancel: () => void;
} {
  const api = useApi();
  const { t } = useTranslation();
  const [state, setState] = useState<DownloadState>({ kind: 'idle' });
  const running = useRef<AbortController | null>(null);

  const cancel = useCallback(() => {
    running.current?.abort();
    running.current = null;
    setState({ kind: 'idle' });
  }, []);

  useEffect(
    () => () => {
      running.current?.abort();
    },
    [],
  );

  // A result's words stay a while, then go.
  useEffect(() => {
    if (state.kind !== 'failed' && state.kind !== 'fellBack') return;
    const timer = setTimeout(() => {
      setState({ kind: 'idle' });
    }, FAILED_WORDS_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [state]);

  const start = useCallback(
    ({ cameraId, fromMs, toMs, stream }: ClipRequest) => {
      if (running.current !== null) return;
      const controller = new AbortController();
      running.current = controller;
      setState({ kind: 'busy' });
      const request = {
        from: new Date(fromMs).toISOString(),
        to: new Date(toMs).toISOString(),
        ...(stream === undefined ? {} : { stream }),
      };
      const until = Date.now() + INDEXING_WAIT_MS;
      // After a restart the recorder indexes its recordings for a while, and the box refuses clips
      // until the index is whole: the download waits that out, busy, rather than failing.
      const ask = async () => {
        for (;;) {
          // Cancelled while it waited: no more is asked, and nothing is said of it.
          controller.signal.throwIfAborted();
          try {
            return await api.downloadClip(cameraId, request, controller.signal);
          } catch (error) {
            if (!isIndexingProblem(error) || controller.signal.aborted) throw error;
            const wait = ((error as ApiError).retryAfterSeconds ?? 0) * 1000 || INDEXING_RETRY_MS;
            if (Date.now() + wait > until) throw error;
            await pause(wait, controller.signal);
          }
        }
      };
      ask().then(
        ({ blob, fileName, stream: held }) => {
          // Closed, or moved on, while the server prepared it: nothing is saved.
          if (controller.signal.aborted) return;
          running.current = null;
          saveFile(blob, fileName);
          // The box takes the other quality where the one asked for (HQ by default) is not kept.
          const asked = stream ?? 'main';
          if (held !== undefined && held !== asked) {
            setState({
              kind: 'fellBack',
              words: held === 'sub' ? t('clipDownload.gotStandard') : t('clipDownload.gotHigh'),
            });
          } else {
            setState({ kind: 'idle' });
          }
        },
        (error: unknown) => {
          if (controller.signal.aborted) return;
          running.current = null;
          setState({ kind: 'failed', words: downloadWords(error, t) });
        },
      );
    },
    [api, t],
  );

  return { state, start, cancel };
}
