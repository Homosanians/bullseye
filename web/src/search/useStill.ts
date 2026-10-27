import { useEffect, useState, type RefObject } from 'react';
import { useApi } from '../api/context';
import { stillMomentOf, useStillLoader, type StillResult } from './stills';

/** A still is asked while its slot is this close to the screen, and let go when it leaves. */
export const STILL_NEAR_PX = 200;

/**
 * The still at `url` for the slot `element`: asked only while the slot is within
 * `STILL_NEAR_PX` of the screen, and the ask aborted when it leaves. A slot with no picture
 * (not yet written, busy, failed) asks again only when it comes into view again, never in a loop.
 * Null until there is an answer, and for a null `url`.
 */
export function useStill(
  url: string | null,
  element: RefObject<Element | null>,
): StillResult | null {
  const loader = useStillLoader();
  const [held, setHeld] = useState<{ url: string; result: StillResult } | null>(null);
  // A picture is shown only while the loader keeps it: one it evicted (and revoked) is asked again.
  const mine = url !== null && held?.url === url ? held.result : null;
  const result =
    url === null
      ? null
      : mine !== null && mine.kind !== 'picture'
        ? mine
        : loader.has(url)
          ? loader.peek(url)
          : null;

  useEffect(() => {
    if (url === null) return;
    const node = element.current;
    let ask: AbortController | null = null;
    const start = () => {
      if (ask !== null) return;
      if (loader.has(url)) {
        // Still kept: shown as it is, without asking.
        const kept = loader.peek(url);
        if (kept) {
          setHeld((last) =>
            last?.url === url &&
            last.result.kind === 'picture' &&
            kept.kind === 'picture' &&
            last.result.url === kept.url
              ? last
              : { url, result: kept },
          );
        }
        return;
      }
      const mine = new AbortController();
      ask = mine;
      void loader.load(url, mine.signal).then((answer) => {
        if (mine.signal.aborted || (answer.kind === 'none' && answer.reason === 'aborted')) return;
        setHeld({ url, result: answer });
      });
    };
    const stop = () => {
      ask?.abort();
      ask = null;
    };
    if (node === null || typeof IntersectionObserver === 'undefined') {
      start();
      return stop;
    }
    const observer = new IntersectionObserver(
      (entries) => {
        const near = entries.some((entry) => entry.isIntersecting);
        if (near) start();
        else stop();
      },
      { rootMargin: `${String(STILL_NEAR_PX)}px` },
    );
    observer.observe(node);
    return () => {
      observer.disconnect();
      stop();
    };
  }, [url, element, loader]);

  return result;
}

/**
 * What an event's still is asked as: the address of its camera's still at `stillMomentOf`, and
 * that moment. Undefined for an event about no camera.
 */
export function useEventStill(event: {
  cameraId: string | null;
  start: string;
  end: string | null;
}): { url: string; atMs: number } | undefined {
  const api = useApi();
  if (event.cameraId === null) return undefined;
  const atMs = stillMomentOf(event);
  return { url: api.footageStillUrl(event.cameraId, atMs), atMs };
}
