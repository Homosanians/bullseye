import { Settings } from 'lucide-react';
import {
  Suspense,
  lazy,
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import { settingDefault } from '../../api/settingDefaults';
import type { Device } from '../../api/types';
import { STACKED_QUERY } from '../../breakpoints';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorBoundary } from '../../components/ErrorBoundary';
import { Icon } from '../../components/Icon';
import { useMediaQuery } from '../../components/useMediaQuery';
import { navigate, parseRoute, setNavigationGuard } from '../../navigation';
import { openedIn, settingsIn, withSettings, type LivePanelTab } from '../liveAddress';
import { ScreenPending } from '../ScreenPending';
import { useSettingsScope } from '../settings/useSettingsScope';
import styles from '../screens.module.css';
import { ZoneStageContext, useZoneStageState, type ZoneStage } from '../zones/zoneStage';

export const CAMERA_SETTINGS = 'Camera settings';

/*
 * The camera's panel is the Settings screen's, most of its code: it is not in Live's first
 * download but loads when an admin first opens it, fetched ahead when the button is pointed at.
 */
const loadCameraPanel = () =>
  Promise.all([import('../settings/CameraPanel'), import('../settings/CamerasSection')]);
const CameraPanel = lazy(async () => ({ default: (await loadCameraPanel())[0].CameraPanel }));
const CameraFacts = lazy(async () => ({ default: (await loadCameraPanel())[1].CameraFacts }));
function preloadCameraPanel() {
  loadCameraPanel().catch(() => undefined);
}

/**
 * "Camera settings" at the right end of the one-camera view's live bar (admins only, owner
 * 2026-11-03): opens the camera's panel, the same one Devices opens, beside the picture. Pressed
 * again, it closes it.
 */
export function CameraSettingsButton({ open, onToggle }: { open: boolean; onToggle: () => void }) {
  return (
    <button
      type="button"
      className={styles.stageButton}
      aria-label={CAMERA_SETTINGS}
      title={CAMERA_SETTINGS}
      aria-expanded={open}
      data-zoomed={open ? '' : undefined}
      onPointerEnter={preloadCameraPanel}
      onFocus={preloadCameraPanel}
      onClick={onToggle}
    >
      <Icon icon={Settings} />
    </button>
  );
}

/**
 * The element the panel is drawn into: in the camera view's page, and inside the full screen while
 * the picture is full screen (only the full-screen element is drawn then). Made outside React, so
 * moving it between the two never mounts the panel anew: its unsaved edits stay.
 */
export function usePanelHost(home: RefObject<HTMLElement | null>): HTMLElement | null {
  const [host] = useState(() => {
    if (typeof document === 'undefined') return null;
    const made = document.createElement('div');
    // The stage's keys (Space, F, M …) are not the panel's: its fields and buttons keep theirs.
    made.setAttribute('data-own-keys', '');
    // No box of its own: the page lays out its children with gaps, and the panel is fixed anyway.
    made.className = styles.livePanelHost ?? '';
    return made;
  });
  useLayoutEffect(() => {
    if (!host) return;
    const place = () => {
      const page = home.current ?? document.body;
      const full = document.fullscreenElement;
      const target = full instanceof HTMLElement && page.contains(full) ? full : page;
      if (host.parentElement !== target) target.appendChild(host);
    };
    place();
    document.addEventListener('fullscreenchange', place);
    return () => {
      document.removeEventListener('fullscreenchange', place);
      host.remove();
    };
  }, [host, home]);
  return host;
}

/** The camera's panel as the camera view opens it: the global layer is read only while it is open. */
function LivePanel({
  device,
  names,
  sheet,
  tab,
  onTabChange,
  onClose,
  onDirty,
}: {
  device: Device;
  names: ReadonlyMap<string, string>;
  sheet: boolean;
  tab: LivePanelTab;
  onTabChange: (tab: LivePanelTab) => void;
  onClose: () => void;
  onDirty: (count: number) => void;
}) {
  const api = useApi();
  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    ownPaths: [],
    inheritedValue: settingDefault,
  });
  return (
    // A panel that fails, its code or its drawing, fails in its own place: the view stays.
    <ErrorBoundary>
      <Suspense fallback={<ScreenPending label={CAMERA_SETTINGS} />}>
        <CameraPanel
          device={device}
          names={names}
          global={global}
          modal={false}
          sheet={sheet}
          tab={tab}
          onTabChange={onTabChange}
          onClose={onClose}
          onSaved={() => undefined}
          onDirty={onDirty}
          overview={<CameraFacts device={device} />}
        />
      </Suspense>
    </ErrorBoundary>
  );
}

export interface CameraSettings {
  /** The tab open, or null while the panel is shut (non-admins: always null). */
  tab: LivePanelTab | null;
  /** The bar's button, for an admin; undefined otherwise. */
  button: ReactNode;
  /** The panel and its leave question, drawn by the view; null while shut. */
  panel: ReactNode;
  /**
   * Asks the open panel to close (Escape over the view): it asks first when it holds edits.
   * `after` hears whether it closed: false when the person chose to keep editing.
   */
  requestClose: (after?: (closed: boolean) => void) => void;
  zoneStage: ZoneStage;
}

/**
 * The camera's settings over its one-camera view. The address holds the open tab
 * (`#/live/<camera>?settings=zones`): opening is a step of the history, so Back closes the panel,
 * and a tab chosen replaces the address. Docked on the right, the picture narrowing beside it; in a
 * stacked view (a phone, an upright tablet) a sheet under the picture. A move away from the camera
 * while the panel holds edits asks first, as Devices does.
 */
export function useCameraSettings({
  path,
  device,
  names,
  page,
}: {
  path: string;
  /** The camera shown large, or null on the grid. */
  device: Device | null;
  names: ReadonlyMap<string, string>;
  page: RefObject<HTMLElement | null>;
}): CameraSettings {
  const isAdmin = usePermissions().isAdmin;
  const asked = settingsIn(path);
  const tab = isAdmin && device !== null ? asked : null;
  const zoneStage = useZoneStageState();
  /** The address this view pushed to open the panel: closing it then is Back. */
  const pushed = useRef<string | null>(null);
  const [dirty, setDirty] = useState(0);
  const [leaving, setLeaving] = useState<string | null>(null);

  const close = useCallback(() => {
    const here = window.location.hash;
    if (pushed.current === here) {
      pushed.current = null;
      window.history.back();
    } else {
      window.location.replace(withSettings(here, null));
    }
  }, []);
  const setTab = useCallback((next: LivePanelTab) => {
    const here = window.location.hash;
    const to = withSettings(here, next);
    if (to === here) return;
    if (pushed.current === here) pushed.current = to;
    window.location.replace(to);
  }, []);
  const open = tab !== null;
  const toggle = () => {
    if (open) {
      requestClose();
      return;
    }
    const to = withSettings(window.location.hash, 'overview');
    pushed.current = to;
    navigate(to);
  };
  /** Who asked to close, told of the answer to "Discard changes?". */
  const closing = useRef<((closed: boolean) => void) | null>(null);
  const requestClose = (after?: (closed: boolean) => void) => {
    if (dirty > 0) {
      closing.current = after ?? null;
      setLeaving(withSettings(window.location.hash, null));
    } else {
      close();
      after?.(true);
    }
  };
  const answer = (closed: boolean) => {
    const after = closing.current;
    closing.current = null;
    after?.(closed);
  };

  // Leaving the camera (another camera, the grid, another screen) with unsaved edits asks first.
  // A Playback or live step of the same camera keeps the panel, and its edits.
  const deviceId = device?.id ?? null;
  const guard = useRef({ dirty, deviceId });
  useEffect(() => {
    guard.current = { dirty, deviceId };
  });
  useEffect(() => {
    if (!open) return;
    setNavigationGuard({
      allow: (to) => {
        const { dirty: count, deviceId: id } = guard.current;
        if (count === 0) return true;
        const route = parseRoute(to);
        if (route.areaId === 'live' && openedIn(route.path) === id && settingsIn(route.path)) {
          return true;
        }
        setLeaving(to);
        return false;
      },
      dirty: () => guard.current.dirty > 0,
    });
    return () => {
      setNavigationGuard(null);
    };
  }, [open]);

  const stacked = useMediaQuery(STACKED_QUERY);
  const host = usePanelHost(page);
  const panel =
    open && device !== null && host !== null
      ? createPortal(
          <ZoneStageContext value={zoneStage}>
            <LivePanel
              key={device.id}
              device={device}
              names={names}
              sheet={stacked}
              tab={tab}
              onTabChange={setTab}
              onClose={close}
              onDirty={setDirty}
            />
          </ZoneStageContext>,
          host,
        )
      : null;

  return {
    tab,
    button: isAdmin ? <CameraSettingsButton open={open} onToggle={toggle} /> : undefined,
    panel: (
      <>
        {panel}
        {leaving !== null && (
          <ConfirmDialog
            title={`Discard changes to ${device?.name ?? 'this camera'}?`}
            confirmLabel="Discard changes"
            destructive
            onCancel={() => {
              setLeaving(null);
              answer(false);
            }}
            onConfirm={() => {
              const to = leaving;
              setLeaving(null);
              setDirty(0);
              guard.current = { dirty: 0, deviceId };
              if (to === withSettings(window.location.hash, null)) close();
              else navigate(to, { force: true });
              answer(true);
            }}
          >
            {dirty === 1
              ? 'The unsaved change to this camera is lost.'
              : `The ${String(dirty)} unsaved changes to this camera are lost.`}
          </ConfirmDialog>
        )}
      </>
    ),
    requestClose,
    zoneStage,
  };
}
