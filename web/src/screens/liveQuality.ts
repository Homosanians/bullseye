import { useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import type { Settings, StreamRole } from '../api/types';

/*
 * Which stream the live view plays (`liveview.quality`, Task 52). One global value with a
 * per-camera override; the camera's own settings answer already has the two merged, so the
 * browser never has to layer them itself.
 *
 * - auto: today's behaviour. The sub stream in the grid, the main stream in the large view,
 *   and a tile that is hovered or pressed opens its main stream out of sight.
 * - high: the main stream everywhere, the grid included.
 * - low: the sub stream everywhere, the large view included.
 *
 * Whatever the setting, the thumbnails beside the large view play the sub stream (a main stream
 * at thumbnail size costs the box and the browser for nothing), a camera with one stream plays
 * what it has, and the viewer's own choice for the moment (the tile's switch in the grid, the
 * LQ/HQ buttons in the large view) wins over the setting until the view is left.
 */

export const LIVE_QUALITIES = ['auto', 'high', 'low'] as const;
export type LiveQuality = (typeof LIVE_QUALITIES)[number];

export const DEFAULT_QUALITY: LiveQuality = 'auto';

/** Where a camera is shown. */
export type LivePlace = 'grid' | 'stage' | 'thumbnail';

/** A quality from a settings value; anything unknown is the default. */
export function asQuality(value: unknown): LiveQuality {
  return LIVE_QUALITIES.find((known) => known === value) ?? DEFAULT_QUALITY;
}

/**
 * The effective quality of a camera: its own override where it has one, else the global value.
 * `camera` is the value of the camera's layer (null: it sets nothing).
 */
export function resolveQuality(camera: LiveQuality | null, global: LiveQuality): LiveQuality {
  return camera ?? global;
}

/**
 * The stream a camera plays in a place. `picked` is the viewer's choice for the moment, if any.
 * A camera with a single stream plays that one, whatever was asked.
 */
export function streamFor(
  quality: LiveQuality,
  place: LivePlace,
  roles: readonly StreamRole[],
  picked?: StreamRole,
): StreamRole {
  const only = roles.length === 1 ? roles[0] : undefined;
  if (only !== undefined) return only;
  const has = (role: StreamRole) => roles.includes(role);
  // A thumbnail is on sub whatever else: not even a pick of the viewer's changes that.
  if (place === 'thumbnail') return has('sub') ? 'sub' : 'main';
  if (picked !== undefined && has(picked)) return picked;
  const wanted: StreamRole =
    quality === 'high' ? 'main' : quality === 'low' ? 'sub' : place === 'stage' ? 'main' : 'sub';
  return has(wanted) ? wanted : has('sub') ? 'sub' : 'main';
}

/** Whether a tile in the grid may open its main stream out of sight, in the hope of being opened. */
export function preparesMain(quality: LiveQuality): boolean {
  // High already plays main; low never shows it unless the viewer asks, and then it is the switch.
  return quality === 'auto';
}

export interface LiveSettings {
  /** Live tiles touch, like a video wall (`liveview.seamless_tiles`). */
  seamless: boolean;
  /** The effective quality of a camera. Auto where the settings cannot be read. */
  qualityOf: (deviceId: string) => LiveQuality;
  /**
   * False while the first open waits for the settings, at most SETTINGS_WAIT_MS, so that a
   * camera set to high does not open its sub stream first and hand over to main. True for good
   * once the settings are in, have failed, or the wait is over.
   */
  ready: boolean;
}

/** The longest the first open waits for the live view's settings. */
export const SETTINGS_WAIT_MS = 300;

function valueOf(settings: Settings, path: string): unknown {
  return settings.values.find((entry) => entry.path === path)?.value;
}

/**
 * Reads the live view's settings for the cameras it shows: the global ones once, and each
 * camera's own the first time its id is seen (they change on the Settings page, and the Live
 * screen is opened anew after that). A reading that fails changes nothing: the live view plays
 * as it did before the settings existed.
 */
export function useLiveSettings(deviceIds: readonly string[]): LiveSettings {
  const api = useApi();
  const [global, setGlobal] = useState<{ seamless: boolean; quality: LiveQuality } | null>(null);
  const [globalDone, setGlobalDone] = useState(false);
  const [cameras, setCameras] = useState<Readonly<Record<string, LiveQuality>>>({});
  const [done, setDone] = useState<ReadonlySet<string>>(new Set());
  const [late, setLate] = useState(false);
  const [latched, setLatched] = useState(false);
  const asked = useRef(new Set<string>());
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      if (timer.current !== null) clearTimeout(timer.current);
      timer.current = null;
    };
  }, []);

  useEffect(() => {
    api.getSettings().then(
      (settings) => {
        if (!alive.current) return;
        setGlobal({
          seamless: valueOf(settings, 'liveview.seamless_tiles') === true,
          quality: asQuality(valueOf(settings, 'liveview.quality')),
        });
        setGlobalDone(true);
      },
      () => {
        if (alive.current) setGlobalDone(true);
      },
    );
  }, [api]);

  const key = deviceIds.join('\n');
  useEffect(() => {
    const ids = key === '' ? [] : key.split('\n');
    // The wait is counted from the first time there is a camera to open.
    if (ids.length > 0 && timer.current === null) {
      timer.current = setTimeout(() => {
        if (alive.current) setLate(true);
      }, SETTINGS_WAIT_MS);
    }
    for (const id of ids) {
      if (asked.current.has(id)) continue;
      asked.current.add(id);
      const finish = () => {
        if (alive.current) setDone((last) => new Set(last).add(id));
      };
      api.getCameraSettings(id).then((settings) => {
        if (!alive.current) return;
        const quality = asQuality(valueOf(settings, 'liveview.quality'));
        setCameras((last) => ({ ...last, [id]: quality }));
        finish();
      }, finish);
    }
  }, [api, key]);

  const resolved = key === '' || (globalDone && key.split('\n').every((id) => done.has(id)));
  const settled = late || resolved;
  // Once it was ready it stays ready: a camera added later does not hold the screen.
  if (settled && key !== '' && !latched) setLatched(true);
  const ready = latched || settled;

  return useMemo(
    () => ({
      seamless: global?.seamless ?? false,
      ready,
      // The camera's own answer is the merged one; before it comes the global value stands.
      qualityOf: (deviceId) =>
        resolveQuality(cameras[deviceId] ?? null, global?.quality ?? DEFAULT_QUALITY),
    }),
    [global, cameras, ready],
  );
}
