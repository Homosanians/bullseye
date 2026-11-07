import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { ApiError } from '../api/client';
import { describeError } from './errors';
import type { SettingValue, Settings, StreamRole } from '../api/types';
import { DEFAULT_FIT, asFit, type PictureFit } from '../video/zoom';
import { DEFAULT_LABELS, asLabelMode, type LabelMode } from './tileLabels';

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

/** The global settings of the live view that the View options popover edits (Task 63). */
export type GlobalLivePath =
  | 'liveview.seamless_tiles'
  | 'liveview.quality'
  | 'liveview.labels'
  | 'liveview.dim_when_catching_up'
  | 'liveview.thumbnails_follow_playback'
  | 'liveview.fit';

/**
 * How a change of a global setting ended: saved, refused for this session (403), or not saved,
 * with why in the box's words (the old value is back).
 */
export type ChangeResult = 'saved' | 'forbidden' | { failed: string };

export interface LiveSettings {
  /** Live tiles touch, like a video wall (`liveview.seamless_tiles`). */
  seamless: boolean;
  /** When a tile shows its name and state (`liveview.labels`). */
  labels: LabelMode;
  /** Whether a picture that is not live is dimmed (`liveview.dim_when_catching_up`). */
  dim: boolean;
  /** Whether the thumbnails play the large view's moment in Playback (`liveview.thumbnails_follow_playback`). */
  follow: boolean;
  /** The global fit (`liveview.fit`), which a camera's own can beat. */
  fit: PictureFit;
  /** The effective quality of a camera. Auto where the settings cannot be read. */
  qualityOf: (deviceId: string) => LiveQuality;
  /** The effective fit of a camera: its own where it has one, else the global value. */
  fitOf: (deviceId: string) => PictureFit;
  /** How many of the cameras read so far have a quality of their own, and how many a fit of their own. */
  overrides: { quality: number; fit: number };
  /** The global quality, apart from any camera's own. */
  quality: LiveQuality;
  /**
   * Writes one global setting through the settings API and shows it at once; a refusal or a
   * failure puts the old value back and says so. The grid never needs a reload.
   */
  change: (path: GlobalLivePath, value: boolean | string) => Promise<ChangeResult>;
  /**
   * False while the first open waits for the settings, at most SETTINGS_WAIT_MS, so that a
   * camera set to high does not open its sub stream first and hand over to main. True for good
   * once the settings are in, have failed, or the wait is over.
   */
  ready: boolean;
}

/** The longest the first open waits for the live view's settings. */
export const SETTINGS_WAIT_MS = 300;

function entryOf(settings: Settings, path: string): SettingValue | undefined {
  return settings.values.find((entry) => entry.path === path);
}

function valueOf(settings: Settings, path: string): unknown {
  return entryOf(settings, path)?.value;
}

interface GlobalValues {
  seamless: boolean;
  quality: LiveQuality;
  labels: LabelMode;
  dim: boolean;
  follow: boolean;
  fit: PictureFit;
}

/** One camera's reading: what it has of its own, and the merged answer as it was read. */
interface CameraValues {
  ownQuality: LiveQuality | null;
  ownFit: PictureFit | null;
  quality: LiveQuality;
  fit: PictureFit;
}

const GLOBAL_KEYS: Record<GlobalLivePath, keyof GlobalValues> = {
  'liveview.seamless_tiles': 'seamless',
  'liveview.quality': 'quality',
  'liveview.labels': 'labels',
  'liveview.dim_when_catching_up': 'dim',
  'liveview.thumbnails_follow_playback': 'follow',
  'liveview.fit': 'fit',
};

function readGlobal(settings: Settings): GlobalValues {
  return {
    // On unless the box says it is off.
    seamless: valueOf(settings, 'liveview.seamless_tiles') !== false,
    quality: asQuality(valueOf(settings, 'liveview.quality')),
    labels: asLabelMode(valueOf(settings, 'liveview.labels')),
    // Off unless the box says it is on.
    dim: valueOf(settings, 'liveview.dim_when_catching_up') === true,
    // On unless the box says it is off.
    follow: valueOf(settings, 'liveview.thumbnails_follow_playback') !== false,
    fit: asFit(valueOf(settings, 'liveview.fit')),
  };
}

const DEFAULT_GLOBAL: GlobalValues = {
  seamless: true,
  quality: DEFAULT_QUALITY,
  labels: DEFAULT_LABELS,
  dim: false,
  follow: true,
  fit: DEFAULT_FIT,
};

/**
 * Reads the live view's settings for the cameras it shows: the global ones once, and each
 * camera's own the first time its id is seen (they change on the Settings page, and the Live
 * screen is opened anew after that). A reading that fails changes nothing: the live view plays
 * as it did before the settings existed. The global ones can also be changed from here (`change`),
 * by the View options popover.
 */
export function useLiveSettings(deviceIds: readonly string[]): LiveSettings {
  const api = useApi();
  const [global, setGlobalState] = useState<GlobalValues | null>(null);
  /** The global values as last set, for `change` to read the value it replaces. */
  const current = useRef<GlobalValues>(DEFAULT_GLOBAL);
  const setGlobal = useCallback((next: GlobalValues) => {
    current.current = next;
    setGlobalState(next);
  }, []);
  const [globalDone, setGlobalDone] = useState(false);
  const [cameras, setCameras] = useState<Readonly<Record<string, CameraValues>>>({});
  const [done, setDone] = useState<ReadonlySet<string>>(new Set());
  const [late, setLate] = useState(false);
  const [latched, setLatched] = useState(false);
  const asked = useRef(new Set<string>());
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const alive = useRef(true);
  /** The newest value asked for each path: an older answer does not undo it. */
  const latest = useRef(new Map<string, number>());
  const counter = useRef(0);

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
        setGlobal(readGlobal(settings));
        setGlobalDone(true);
      },
      () => {
        if (alive.current) setGlobalDone(true);
      },
    );
  }, [api, setGlobal]);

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
        const fit = asFit(valueOf(settings, 'liveview.fit'));
        const own = (path: string) => entryOf(settings, path)?.source === 'camera';
        setCameras((last) => ({
          ...last,
          [id]: {
            quality,
            fit,
            ownQuality: own('liveview.quality') ? quality : null,
            ownFit: own('liveview.fit') ? fit : null,
          },
        }));
        finish();
      }, finish);
    }
  }, [api, key]);

  const change = useCallback(
    async (path: GlobalLivePath, value: boolean | string): Promise<ChangeResult> => {
      const field = GLOBAL_KEYS[path];
      const ask = ++counter.current;
      latest.current.set(path, ask);
      const before = current.current[field];
      setGlobal({ ...current.current, [field]: coerce(path, value) });
      try {
        await api.updateSettings({ values: { [path]: value } });
        return 'saved';
      } catch (error) {
        // Put the old value back, unless a newer choice of the same setting was made meanwhile.
        if (alive.current && latest.current.get(path) === ask) {
          setGlobal({ ...current.current, [field]: before });
        }
        if (error instanceof ApiError && error.status === 403) return 'forbidden';
        const { title, detail } = describeError(error);
        return { failed: detail ? `${title}. ${detail}` : title };
      }
    },
    [api, setGlobal],
  );

  const resolved = key === '' || (globalDone && key.split('\n').every((id) => done.has(id)));
  const settled = late || resolved;
  // Once it was ready it stays ready: a camera added later does not hold the screen.
  if (settled && key !== '' && !latched) setLatched(true);
  const ready = latched || settled;

  return useMemo(() => {
    const base = global ?? DEFAULT_GLOBAL;
    const known = Object.values(cameras);
    return {
      seamless: base.seamless,
      labels: base.labels,
      dim: base.dim,
      follow: base.follow,
      fit: base.fit,
      quality: base.quality,
      ready,
      change,
      overrides: {
        quality: known.filter((camera) => camera.ownQuality !== null).length,
        fit: known.filter((camera) => camera.ownFit !== null).length,
      },
      // A camera's own value beats the global one. Without either (the global reading failed),
      // the camera's merged answer stands.
      qualityOf: (deviceId) => {
        const camera = cameras[deviceId];
        return (
          camera?.ownQuality ?? (global ? global.quality : (camera?.quality ?? DEFAULT_QUALITY))
        );
      },
      fitOf: (deviceId) => {
        const camera = cameras[deviceId];
        return camera?.ownFit ?? (global ? global.fit : (camera?.fit ?? DEFAULT_FIT));
      },
    };
  }, [global, cameras, ready, change]);
}

/** A value as the setting's own type. */
function coerce(
  path: GlobalLivePath,
  value: boolean | string,
): boolean | LiveQuality | LabelMode | PictureFit {
  switch (path) {
    case 'liveview.seamless_tiles':
    case 'liveview.dim_when_catching_up':
    case 'liveview.thumbnails_follow_playback':
      return value === true;
    case 'liveview.quality':
      return asQuality(value);
    case 'liveview.labels':
      return asLabelMode(value);
    case 'liveview.fit':
      return asFit(value);
  }
}
