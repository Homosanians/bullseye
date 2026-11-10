import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { StreamRole } from '../../api/types';

/*
 * The download of one span of a camera as an MP4 (`GET devices/{id}/clip`), shared by the event
 * player, the case's clips and the timeline's clip range: busy while the server makes the file,
 * abandoned when the screen that asked goes away, and a failure said in words for a while.
 */

/** The longest clip the server makes (`ClipApi.MaxSpan`). */
export const MAX_CLIP_MS = 30 * 60_000;

/** How long the words of a failed download stay. */
const FAILED_WORDS_MS = 6000;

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

export function downloadWords(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 403) return 'You may not download footage of this camera.';
    if (error.status === 404) return 'No footage was kept of this clip.';
    if (error.status === 429) return 'Another download is under way. Try again when it ends.';
    if (error.status === 422) return 'The server will not make a clip of this span.';
  }
  return 'The clip could not be downloaded. Try again.';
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
      api
        .downloadClip(
          cameraId,
          {
            from: new Date(fromMs).toISOString(),
            to: new Date(toMs).toISOString(),
            ...(stream === undefined ? {} : { stream }),
          },
          controller.signal,
        )
        .then(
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
            setState({ kind: 'failed', words: downloadWords(error) });
          },
        );
    },
    [api, t],
  );

  return { state, start, cancel };
}
