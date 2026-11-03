import { useEffect, useState, type RefObject } from 'react';
import { useApi } from '../api/context';
import { stillMomentOf, useStillLoader, type StillResult } from './stills';

/** A slot this close to the screen counts as on it: its still is asked before those further off. */
export const STILL_NEAR_PX = 200;

/**
 * The still at `url` for the slot `element`. Every slot asks; one within `STILL_NEAR_PX` of the
 * screen goes before those further off, and scrolling only changes the turn. The ask is aborted
 * when the slot leaves the page. A slot with no picture (not yet written, busy, failed) asks again
 * only when it comes into view again, never in a loop.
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
    const mine = new AbortController();
    /** Asked and not yet answered, or answered with a picture: nothing to ask again. */
    let asking = false;
    let shown = false;
    /** Answered with no picture: asked again only when it comes into view. */
    let missed = false;
    const start = (near: boolean) => {
      if (asking || shown) return;
      if (loader.has(url)) {
        // Still kept: shown as it is, without asking.
        const kept = loader.peek(url);
        if (kept) {
          shown = true;
          loader.near(url, near);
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
      asking = true;
      void loader.load(url, mine.signal, near, node).then((answer) => {
        asking = false;
        if (mine.signal.aborted || (answer.kind === 'none' && answer.reason === 'aborted')) return;
        shown = answer.kind === 'picture';
        missed = !shown;
        setHeld({ url, result: answer });
      });
    };
    if (node === null || typeof IntersectionObserver === 'undefined') {
      start(true);
      return () => {
        mine.abort();
      };
    }
    // Every slot asks, on screen or not: what is on (or near) the screen goes first, the rest
    // after. Scrolling changes only the turn; nothing is cancelled until the slot leaves the page.
    // A slot with no picture (not yet written, busy, failed) asks again when it comes into view.
    const observer = new IntersectionObserver(
      (entries) => {
        const near = entries.some((entry) => entry.isIntersecting);
        if (asking) loader.near(url, near);
        else if (shown && loader.has(url)) {
          if (near) loader.near(url, true);
        } else if (missed) {
          // No picture last time: asked again only when it comes into view.
          if (near) {
            missed = false;
            start(true);
          }
        } else {
          // Never asked, or let go by the loader while away: asked (again).
          shown = false;
          start(near);
        }
      },
      { rootMargin: `${String(STILL_NEAR_PX)}px` },
    );
    observer.observe(node);
    return () => {
      observer.disconnect();
      mine.abort();
      loader.release(url);
    };
  }, [url, element, loader]);

  return result;
}

/**
 * What an event's still is asked as: the address of its camera's still at `stillMomentOf`, and
 * that moment, and the event's start for its time chip. Undefined for an event about no camera.
 */
export function useEventStill(event: {
  cameraId: string | null;
  start: string;
  end: string | null;
}): { url: string; atMs: number; eventMs: number } | undefined {
  const api = useApi();
  if (event.cameraId === null) return undefined;
  const atMs = stillMomentOf(event);
  // The picture's time chip shows the event's time.
  return { url: api.footageStillUrl(event.cameraId, atMs), atMs, eventMs: Date.parse(event.start) };
}
