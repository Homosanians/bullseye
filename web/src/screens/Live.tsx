import { useEffect, useMemo, useState, type CSSProperties } from 'react';
import { useApi } from '../api/context';
import { sessionLost } from '../api/sessionLost';
import type { Device, StreamRole } from '../api/types';
import { Button } from '../components/Button';
import { Status } from '../components/Status';
import { LiveGridContext, type LiveGridShared } from '../video/context';
import { ConnectionSlots, sharedSessionCheck } from '../video/liveGrid';
import { describeError } from './errors';
import { LiveTile } from './LiveTile';
import styles from './screens.module.css';

/** The list of cameras is read again this often while the tab shows, and whenever it is shown again. */
export const DEVICES_REFRESH_MS = 30_000;

/** As many columns as make a wall of the cameras: 1, 2, 3, 4 for up to 1, 4, 9, 16 of them; six at most. */
export function columnsFor(count: number): number {
  return Math.max(1, Math.min(6, Math.ceil(Math.sqrt(count))));
}

type Load =
  | { status: 'loading' }
  | { status: 'ready'; devices: Device[] }
  | { status: 'failed'; error: unknown };

/**
 * The live grid: every camera's sub stream, the main stream where a tile is switched to it.
 * Only tiles on screen play, and at most `MAX_LIVE_CONNECTIONS` of them at once.
 */
export function Live() {
  const api = useApi();
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);
  /** The streams the user chose, by device id. A tile without a choice plays the sub stream. */
  const [chosen, setChosen] = useState<Record<string, StreamRole>>({});
  const [announcement, setAnnouncement] = useState<string | null>(null);

  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setLoad({ status: 'ready', devices });
      },
      (error: unknown) => {
        if (current) setLoad({ status: 'failed', error });
      },
    );
    return () => {
      current = false;
    };
  }, [api, attempt]);

  // Cameras are added, renamed and go offline while this screen is open. A reading that fails
  // changes nothing: the tiles play on, and a lost session is told by the client itself.
  useEffect(() => {
    let current = true;
    const refresh = () => {
      if (document.visibilityState === 'hidden') return;
      api.listDevices().then(
        (devices) => {
          if (!current) return;
          setLoad((last) => (last.status === 'ready' ? { status: 'ready', devices } : last));
        },
        () => undefined,
      );
    };
    const timer = setInterval(refresh, DEVICES_REFRESH_MS);
    document.addEventListener('visibilitychange', refresh);
    return () => {
      current = false;
      clearInterval(timer);
      document.removeEventListener('visibilitychange', refresh);
    };
  }, [api]);

  const shared = useMemo<LiveGridShared>(
    () => ({
      slots: new ConnectionSlots(),
      // A socket that was refused cannot say why. If the session is gone, the whole app must know.
      checkSession: sharedSessionCheck(async () => {
        const signedIn = (await api.getSession()).state === 'signedIn';
        if (!signedIn) sessionLost.raise();
        return signedIn;
      }),
      announce: setAnnouncement,
    }),
    [api],
  );

  const devices = load.status === 'ready' ? load.devices : [];

  return (
    <div className={styles.page}>
      {/* Always mounted, so that its text is a change a screen reader announces. */}
      <Status className={load.status === 'loading' ? styles.message : 'sr-only'}>
        {load.status === 'loading' ? 'Loading cameras…' : announcement}
      </Status>
      {load.status === 'failed' && (
        <div role="alert" className={`${styles.message} ${styles.messageError}`}>
          <span>The cameras could not be loaded. {describeError(load.error).title}.</span>
          <Button
            onClick={() => {
              setLoad({ status: 'loading' });
              setAttempt((count) => count + 1);
            }}
          >
            Try again
          </Button>
        </div>
      )}
      {load.status === 'ready' && devices.length === 0 && (
        <p className={styles.message}>
          No camera is added yet. <a href="#/devices">Add one under Devices</a>
        </p>
      )}
      {devices.length > 0 && (
        <LiveGridContext value={shared}>
          <ul
            className={styles.liveGrid}
            aria-label="Cameras"
            style={{ '--live-columns': columnsFor(devices.length) } as CSSProperties}
          >
            {devices.map((device, index) => {
              const roles = device.streams.map((stream) => stream.role);
              // A camera with one stream has only "main"; the tile plays what there is.
              const fallback = roles.includes('sub') ? 'sub' : 'main';
              const wanted = chosen[device.id];
              const role = wanted !== undefined && roles.includes(wanted) ? wanted : fallback;
              const playing = device.streams.find((stream) => stream.role === role);
              return (
                <li key={device.id}>
                  <LiveTile
                    deviceId={device.id}
                    name={device.name}
                    stream={role}
                    codec={playing?.codec}
                    frameRate={playing?.frameRate}
                    offline={device.status === 'offline'}
                    order={index}
                    streams={roles}
                    href={`#/timeline/${encodeURIComponent(device.id)}`}
                    onStreamChange={(next) => {
                      setChosen((previous) => ({ ...previous, [device.id]: next }));
                    }}
                  />
                </li>
              );
            })}
          </ul>
        </LiveGridContext>
      )}
    </div>
  );
}
