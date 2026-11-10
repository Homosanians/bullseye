import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import { useStillLoader } from '../../search/stills';
import { useKeyframeSource } from '../../video/keyframeSource';
import type { PictureSource } from '../pictureLayer';

/*
 * The grid's scrub preview: while the handle of the grid's timeline is
 * dragged, each tile on screen shows its camera's picture at the dragged moment, from the stills
 * API through the app's one StillLoader (at most `STILLS_IN_FLIGHT` asked at once). A moment is
 * asked about four times a second at most; a newer one cancels what is still on its way. On the
 * release the final moment is asked for and the tiles seek as before; each tile keeps its still
 * until its own picture is at that moment (or `SCRUB_HOLD_MS` passes), so it does not flash back
 * to the old moment.
 *
 * The pictures are the scrub's own (`StillLoader.loadOwn`): a drag over many tiles would push the
 * strip's and Search's pictures out of the loader's list, and their addresses with them. A tile's
 * picture goes when the next one for it comes, and all of them when the scrub ends; the tile has
 * drawn it by then (`HeldPicture`), so nothing on screen reads a picture that is gone.
 *
 * Where this browser decodes the cameras' keyframes (WebCodecs, `keyframeSource.ts`), a tile's
 * picture is the recording's own keyframe, decoded here, instead of the box's still: a moment is
 * asked about up to ten times a second (`SCRUB_KEYFRAME_EVERY_MS`), a moment within a keyframe's
 * span already here costs no request, and the next keyframes in the drag's direction are fetched
 * with it. The ask before stays on its way while the next is asked (a slow answer is not lost to a
 * fast hand); an answer older than the one on its tile is dropped. A camera whose codec this
 * browser cannot decode keeps the stills.
 */

/** The least time between two moments asked for while the handle moves: about four a second. */
export const SCRUB_EVERY_MS = 250;
/** The same, where the keyframes are decoded here: about ten a second. */
export const SCRUB_KEYFRAME_EVERY_MS = 100;
/** The keyframes fetched ahead in the drag's direction. */
export const SCRUB_AHEAD = 2;
/** The longest the pictures of the released moment stay over the tiles while they seek. */
export const SCRUB_HOLD_MS = 2000;

export interface GridScrub {
  /**
   * Each camera's picture at the moment shown (a still's address, or a keyframe decoded here), by
   * camera id; empty while nothing is scrubbed.
   */
  stills: ReadonlyMap<string, PictureSource>;
  /**
   * The moment the handle was let go at, while its stills wait for the tiles: each tile drops
   * its still once its own picture is at this moment (`scrubStillShown`). Null during a drag.
   */
  releasedAt: number | null;
  /** The handle is at this moment (a drag). */
  preview: (atMs: number) => void;
  /** The handle was let go at this moment: the final one is asked for, and the tiles seek. */
  release: (atMs: number) => void;
  /** The drag ended without a seek: the pictures go. */
  cancel: () => void;
}

const NONE: ReadonlyMap<string, PictureSource> = new Map();

/** Lets go of a picture: a still's object address is revoked, a decoded keyframe closed. */
function letGo(picture: PictureSource | undefined): void {
  if (picture === undefined) return;
  if (typeof picture !== 'string') picture.close();
  // A test's page may have other addresses.
  else if (picture.startsWith('blob:')) URL.revokeObjectURL(picture);
}

/** A tile's picture this near the released moment has landed there (Live's `SEEK_LANDED_MS`). */
export const SCRUB_LANDED_MS = 1000;

/**
 * Whether a tile still shows its scrub still: always during a drag; after the release until the
 * tile's own picture (`pictureMs`, null while it has none) is at the released moment.
 */
export function scrubStillShown(releasedAt: number | null, pictureMs: number | null): boolean {
  if (releasedAt === null) return true;
  return pictureMs === null || Math.abs(pictureMs - releasedAt) > SCRUB_LANDED_MS;
}

/**
 * The ids of the tiles whose box lies (at least partly) within the viewport, and within `clip`
 * where the tiles scroll in a box of their own (the phone's compact block): a tile scrolled out
 * of it is still inside the window, behind what follows the block, but it is not seen.
 */
export function tilesOnScreen(
  tiles: readonly {
    id: string;
    box: Pick<DOMRect, 'top' | 'bottom' | 'left' | 'right' | 'width'>;
  }[],
  viewport: { width: number; height: number },
  clip?: Pick<DOMRect, 'top' | 'bottom' | 'left' | 'right'>,
): string[] {
  const top = Math.max(0, clip?.top ?? 0);
  const bottom = Math.min(viewport.height, clip?.bottom ?? viewport.height);
  const left = Math.max(0, clip?.left ?? 0);
  const right = Math.min(viewport.width, clip?.right ?? viewport.width);
  return tiles
    .filter(
      ({ box }) =>
        box.width > 0 &&
        box.bottom > top &&
        box.top < bottom &&
        box.right > left &&
        box.left < right,
    )
    .map((tile) => tile.id);
}

/**
 * `visible` names the cameras whose tiles are on screen now: only they are asked about.
 * `footage` is the grid's own answer of whether a camera has footage at a moment (the
 * thumbnails' and tiles' `footageAt`): a camera known to have none there is not asked, and its
 * tile shows its own picture (the gap) instead of a stale still.
 */
export function useGridScrub(
  visible: () => readonly string[],
  footage?: (deviceId: string, atMs: number) => boolean | null,
): GridScrub {
  const api = useApi();
  const loader = useStillLoader();
  const keyframes = useKeyframeSource();
  const [stills, setStills] = useState<ReadonlyMap<string, PictureSource>>(NONE);
  const [releasedAt, setReleasedAt] = useState<number | null>(null);
  const pending = useRef<number | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const hold = useRef<ReturnType<typeof setTimeout> | null>(null);
  const lastAsked = useRef(-Infinity);
  /** The newest ask of keyframes decoded here, and the one before it, left on its way. */
  const asking = useRef<AbortController | null>(null);
  const before = useRef<AbortController | null>(null);
  /** The stills on their way (each newer moment cancels them), and when they were last asked. */
  const stillAsking = useRef<AbortController | null>(null);
  const lastStillAsk = useRef(-Infinity);
  /** The stills of a moment asked sooner than their pace allows, asked when it does. */
  const stillTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** Each tile's newest ask whose picture is on it: an older answer is late. */
  const shownAsk = useRef(new Map<string, number>());
  const asks = useRef(0);
  /** The moment asked last, for the drag's direction. */
  const lastMoment = useRef<number | null>(null);
  const scrubbing = useRef(false);
  const latest = useRef({ visible, footage });
  useEffect(() => {
    latest.current = { visible, footage };
  });
  /** The scrub's own picture of each tile, let go when replaced or when the scrub ends. */
  const own = useRef(new Map<string, PictureSource>());
  /** A tile's picture now (null: none); the one it replaces goes. */
  const put = useCallback((id: string, url: PictureSource | null) => {
    const replaced = own.current.get(id);
    if (replaced === url) return;
    if (url === null) own.current.delete(id);
    else own.current.set(id, url);
    letGo(replaced);
    setStills((last) => {
      if (url === null && !last.has(id)) return last;
      const next = new Map(last);
      if (url === null) next.delete(id);
      else next.set(id, url);
      return next;
    });
  }, []);
  /** Every picture goes. */
  const clearAll = useCallback(() => {
    for (const url of own.current.values()) letGo(url);
    own.current.clear();
    shownAsk.current.clear();
    lastMoment.current = null;
    setStills(NONE);
  }, []);
  /** Every ask on its way is let go of. */
  const abortAll = useCallback(() => {
    asking.current?.abort();
    asking.current = null;
    before.current?.abort();
    before.current = null;
    stillAsking.current?.abort();
    stillAsking.current = null;
    if (stillTimer.current !== null) clearTimeout(stillTimer.current);
    stillTimer.current = null;
  }, []);

  const clearTimers = () => {
    if (timer.current !== null) clearTimeout(timer.current);
    timer.current = null;
    if (hold.current !== null) clearTimeout(hold.current);
    hold.current = null;
  };

  /**
   * Asks every visible tile's camera for its picture at `atMs`. With stills, what was still on its
   * way is cancelled; with keyframes decoded here, the ask before stays and any older one goes.
   */
  const ask = useCallback(
    (atMs: number, final: boolean) => {
      lastAsked.current = Date.now();
      const order = (asks.current += 1);
      const direction = lastMoment.current === null ? 0 : Math.sign(atMs - lastMoment.current);
      lastMoment.current = atMs;
      /** A tile's answer: shown unless its ask was given up or a newer ask's is on the tile. */
      const land = (id: string, picture: PictureSource, signal: AbortSignal) => {
        if (signal.aborted || (shownAsk.current.get(id) ?? 0) > order) {
          letGo(picture);
          return;
        }
        shownAsk.current.set(id, order);
        put(id, picture);
      };
      /** The box's stills of some tiles, on the stills' own controller (`stillAsking`). */
      const stills = (ids: readonly string[], controller: AbortController) => {
        for (const id of ids) {
          void loader.loadOwn(api.footageStillUrl(id, atMs), controller.signal).then((result) => {
            if (result.kind === 'picture') land(id, result.url, controller.signal);
          });
        }
      };
      const ids = latest.current.visible();
      const stillTiles: string[] = [];
      let keyframeController: AbortController | null = null;
      for (const id of ids) {
        if (latest.current.footage?.(id, atMs) === false) {
          put(id, null);
          continue;
        }
        if (!keyframes || keyframes.unsupported(id, 'sub')) {
          stillTiles.push(id);
          continue;
        }
        if (keyframeController === null) {
          // Keyframes cost the box no picture: the ask before may still bring one to a slow tile.
          before.current?.abort();
          before.current = asking.current;
          keyframeController = new AbortController();
          asking.current = keyframeController;
        }
        const controller = keyframeController;
        const spacing = keyframes.spacing(id, 'sub');
        const ahead =
          direction === 0
            ? []
            : Array.from({ length: SCRUB_AHEAD }, (_, n) => atMs + direction * (n + 1) * spacing);
        void keyframes.load(id, 'sub', atMs, controller.signal, ahead).then((result) => {
          if (result.kind === 'picture') land(id, result.picture, controller.signal);
          else if (result.reason === 'unsupported' && !controller.signal.aborted) {
            // This camera cannot be decoded here: its still, with the stills on their way.
            stillAsking.current ??= new AbortController();
            stills([id], stillAsking.current);
          }
        });
      }
      if (stillTiles.length > 0) {
        // The stills keep their own pace (four a second) and cancel what is on its way, as ever:
        // each costs the box a picture.
        const owed = () => {
          stillTimer.current = null;
          stillAsking.current?.abort();
          const controller = new AbortController();
          stillAsking.current = controller;
          lastStillAsk.current = Date.now();
          stills(stillTiles, controller);
        };
        if (stillTimer.current !== null) clearTimeout(stillTimer.current);
        stillTimer.current = null;
        const wait = final ? 0 : lastStillAsk.current + SCRUB_EVERY_MS - Date.now();
        if (wait <= 0) owed();
        else stillTimer.current = setTimeout(owed, wait);
      }
      if (final && ids.length === 0) clearAll();
    },
    [api, loader, keyframes, put, clearAll],
  );

  const preview = useCallback(
    (atMs: number) => {
      if (!scrubbing.current) {
        // A new drag: the last release's hold must not fire under it and take its stills away.
        if (hold.current !== null) clearTimeout(hold.current);
        hold.current = null;
        setReleasedAt(null);
      }
      scrubbing.current = true;
      pending.current = atMs;
      if (timer.current !== null) return;
      const every = keyframes ? SCRUB_KEYFRAME_EVERY_MS : SCRUB_EVERY_MS;
      const wait = Math.max(0, lastAsked.current + every - Date.now());
      timer.current = setTimeout(() => {
        timer.current = null;
        if (pending.current !== null && scrubbing.current) ask(pending.current, false);
      }, wait);
    },
    [ask, keyframes],
  );

  const release = useCallback(
    (atMs: number) => {
      if (!scrubbing.current) return;
      scrubbing.current = false;
      clearTimers();
      pending.current = null;
      setReleasedAt(atMs);
      ask(atMs, true);
      // The tiles drop their stills as their pictures land; at the latest, all go now.
      hold.current = setTimeout(() => {
        hold.current = null;
        abortAll();
        clearAll();
        setReleasedAt(null);
      }, SCRUB_HOLD_MS);
    },
    [ask, abortAll, clearAll],
  );

  const cancel = useCallback(() => {
    scrubbing.current = false;
    clearTimers();
    pending.current = null;
    abortAll();
    clearAll();
    setReleasedAt(null);
  }, [abortAll, clearAll]);

  // Leaving the grid lets go of what is on its way, and of the pictures.
  useEffect(() => {
    const pictures = own.current;
    return () => {
      if (timer.current !== null) clearTimeout(timer.current);
      if (hold.current !== null) clearTimeout(hold.current);
      asking.current?.abort();
      before.current?.abort();
      stillAsking.current?.abort();
      if (stillTimer.current !== null) clearTimeout(stillTimer.current);
      for (const url of pictures.values()) letGo(url);
      pictures.clear();
    };
  }, []);

  return { stills, releasedAt, preview, release, cancel };
}
