import {
  Suspense,
  lazy,
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import { settingDefault } from '../../api/settingDefaults';
import type { Device } from '../../api/types';
import { STACKED_QUERY } from '../../breakpoints';
import { ErrorBoundary } from '../../components/ErrorBoundary';
import { useMediaQuery } from '../../components/useMediaQuery';
import { usePanelHost } from '../live/LiveCameraSettings';
import type { PlaybackView } from '../playback';
import type { ZoneClock } from '../zoneClock';
import { ScreenPending } from '../ScreenPending';
import { ReplayPicture } from './ReplayStage';
import type { ReplayZone } from './ReplayOverlay';
import type { ReplayEntry, ReplaySpan } from './replayEntry';
import { DEFAULT_REPLAY_LAYERS, type ReplayLayers } from './replayLayers';
import type { PlayerStream } from './replayTrace';
import { useReplay } from './useReplay';

/*
 * The replay's panel (its settings and its strip) is drawn only once a replay is opened: its code,
 * with the detection settings it shares, is not in Live's first download but loads then.
 */
const ReplayPanel = lazy(async () => ({ default: (await import('./ReplayPanel')).ReplayPanel }));

const MAX_SECONDS = 'analysis.replay_max_seconds';

/** `analysis.replay_max_seconds` as the box has it, the built-in default until it is read. */
function useMaxSeconds(admin: boolean): number {
  const api = useApi();
  const fallback = settingDefault(MAX_SECONDS);
  const [read, setRead] = useState<number | null>(null);
  useEffect(() => {
    if (!admin) return undefined;
    let live = true;
    api.getSettings().then(
      (settings) => {
        const value = settings.values.find((one) => one.path === MAX_SECONDS)?.value;
        if (live && typeof value === 'number') setRead(value);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, admin]);
  return read ?? (typeof fallback === 'number' ? fallback : 120);
}

interface Opened {
  cameraId: string;
  span: ReplaySpan;
  /** The stream the player showed when it opened: the span is on its clock. */
  playerStream: PlayerStream;
}

export interface LiveReplay {
  /** The entry the clip bar and the events window offer; null where no replay starts. */
  entry: ReplayEntry | null;
  /** The overlay of the camera shown large while the panel is open, for its picture. */
  overlay: ReactNode;
  /** The panel, drawn by the view; null while shut. */
  panel: ReactNode;
  open: boolean;
  /** Closes the panel and cancels its replay. */
  close: () => void;
}

/**
 * An analysis replay over the one-camera view in Playback (Task 9b): the entry for an
 * administrator (`ChangeSystemSettings` is an administrator's), the camera's replay, the overlay
 * over its picture and the panel beside it (a sheet under the picture when stacked). The panel and
 * the camera's settings panel take the same place, so one closes the other. Closing the panel, a
 * move to another camera, or the view going live cancels the replay.
 */
export function useLiveReplay({
  device,
  playing,
  playback,
  clock,
  page,
  settingsOpen,
  closeSettings,
}: {
  /** The camera shown large, or null. */
  device: Device | null;
  /** True in Playback: a recording is on the screen. */
  playing: boolean;
  playback: PlaybackView;
  clock: ZoneClock;
  page: RefObject<HTMLElement | null>;
  settingsOpen: boolean;
  /** Asks the camera's settings to close; `after` hears whether they did (false: kept editing). */
  closeSettings: (after?: (closed: boolean) => void) => void;
}): LiveReplay {
  const { t } = useTranslation('core');
  const api = useApi();
  const admin = usePermissions().isAdmin;
  const maxSeconds = useMaxSeconds(admin);
  const [opened, setOpened] = useState<Opened | null>(null);
  /** Asked for while the camera's settings close: it opens once they are gone. */
  const [pending, setPending] = useState<Opened | null>(null);
  const [layers, setLayers] = useState<ReplayLayers>(DEFAULT_REPLAY_LAYERS);
  const [zones, setZones] = useState<{ cameraId: string; zones: ReplayZone[] } | null>(null);
  const cameraId = device?.id ?? null;
  const replay = useReplay(opened?.cameraId ?? cameraId ?? '');
  const host = usePanelHost(page);
  // Stacked (a phone, an upright tablet), a sheet under the picture, as the camera's settings.
  const stacked = useMediaQuery(STACKED_QUERY);
  const { start, cancel } = replay;

  const close = useCallback(() => {
    setOpened(null);
  }, []);
  // Shut, the replay is cancelled: by its close button, Escape, another camera or going live.
  const wanted = opened !== null;
  useEffect(() => {
    if (!wanted) cancel();
  }, [wanted, cancel]);

  const role = playback.role;
  const busy = replay.busy;
  const open = useCallback(
    (span: ReplaySpan) => {
      if (cameraId === null) return;
      // A second press while the same span starts or waits is the first one (a double click).
      const same = (one: Opened | null) =>
        one !== null &&
        one.cameraId === cameraId &&
        one.span.fromMs === span.fromMs &&
        one.span.toMs === span.toMs;
      if (same(pending) || (same(opened) && busy)) return;
      const playerStream: PlayerStream = role === 'main' ? 'main' : 'sub';
      const asked = { cameraId, span, playerStream };
      if (!settingsOpen) {
        setOpened(asked);
        return;
      }
      // The camera's settings close first; with unsaved edits they ask, and the replay waits for
      // the answer: it starts once they are gone, and is dropped if the person keeps editing. It
      // never holds the box's one replay behind a panel it cannot be seen in.
      setPending(asked);
      closeSettings((closed) => {
        if (!closed) setPending(null);
      });
    },
    [cameraId, settingsOpen, closeSettings, role, pending, opened, busy],
  );

  // The settings are gone: the replay asked for meanwhile opens.
  if (pending !== null && !settingsOpen) {
    setPending(null);
    setOpened(pending);
  }

  // Each replay opened starts once, when it is shown (never behind the camera's settings).
  const startedFor = useRef<Opened | null>(null);
  useEffect(() => {
    if (opened === null || settingsOpen || startedFor.current === opened) return;
    startedFor.current = opened;
    start({
      from: new Date(opened.span.fromMs).toISOString(),
      to: new Date(opened.span.toMs).toISOString(),
      stream: 'auto',
      playerStream: opened.playerStream,
    });
  }, [opened, settingsOpen, start]);

  // Another camera, or the view gone live: the panel closes.
  const stale = opened !== null && (opened.cameraId !== cameraId || !playing);
  if (stale) setOpened(null);
  // The camera's settings opened over it: the panel closes. (Opening a replay closes the
  // settings; the panel waits for them to go.)
  const [settingsWere, setSettingsWere] = useState(settingsOpen);
  if (settingsWere !== settingsOpen) {
    setSettingsWere(settingsOpen);
    if (settingsOpen && opened !== null) setOpened(null);
  }

  // The camera's zones, for their outlines and names.
  const zonesOf = opened?.cameraId ?? null;
  useEffect(() => {
    if (zonesOf === null) return undefined;
    let live = true;
    api.getZones(zonesOf).then(
      (list) => {
        if (live) setZones({ cameraId: zonesOf, zones: list });
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, zonesOf]);

  const entry = useMemo<ReplayEntry | null>(
    () => (admin && cameraId !== null && playing ? { cameraId, maxSeconds, open } : null),
    [admin, cameraId, playing, maxSeconds, open],
  );

  // The overlay and the strip follow the stream the player shows now (LQ or HQ may change).
  const current: PlayerStream = playback.role === 'main' ? 'main' : 'sub';
  const shown = opened !== null && !stale && !settingsOpen;
  const overlay =
    shown && opened.cameraId === cameraId ? (
      <ReplayPicture
        trace={replay.trace}
        version={replay.version}
        time={playback.time}
        playerStream={current}
        layers={layers}
        zones={zones?.cameraId === opened.cameraId ? zones.zones : []}
      />
    ) : null;

  const panel =
    shown && host !== null
      ? createPortal(
          // A replay panel that fails stays in its place: the view stays, and another replay starts clean.
          <ErrorBoundary
            key={`${opened.cameraId}:${String(opened.span.fromMs)}:${String(opened.span.toMs)}`}
          >
            <Suspense fallback={<ScreenPending label={t('analysisReplay.panel.title')} />}>
              <ReplayPanel
                span={opened.span}
                clock={clock}
                replay={replay}
                playerStream={current}
                spanStream={opened.playerStream}
                time={playback.time}
                onSeek={playback.seek}
                layers={layers}
                onLayers={setLayers}
                sheet={stacked}
                onClose={close}
                zones={zones?.cameraId === opened.cameraId ? zones.zones : undefined}
              />
            </Suspense>
          </ErrorBoundary>,
          host,
        )
      : null;

  return { entry, overlay, panel, open: shown, close };
}
