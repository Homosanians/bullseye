import { ChevronDown } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { DeviceStatus } from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Icon } from '../../components/Icon';
import { StatusDot } from '../../components/StatusDot';
import { StillImage } from '../../search/StillImage';
import { formatClock } from '../../time/boxTime';
import { isUnreachable, statusDot } from '../deviceLook';
import styles from './CameraPicker.module.css';

/** A camera of the picker: its status, where the list knows it, marks it offline as the grid does. */
export interface PickerCamera {
  id: string;
  name: string;
  status?: DeviceStatus;
}

export interface CameraPickerProps {
  /** Every camera, in the grid's order. */
  cameras: PickerCamera[];
  /** In Playback: the deleted cameras whose footage is kept, in their own group after the others. */
  deleted?: PickerCamera[];
  /** The camera open now. */
  currentId: string;
  /** Another camera is picked: the screen opens it as a swipe does. */
  onPick: (id: string) => void;
  /** No switching now (a panel, a replay or calibration is open): the button is disabled. */
  disabled?: boolean;
}

/** The still's width: two tiles side by side on a phone. */
const STILL_WIDTH = 320;
/**
 * The stills are asked again once a minute at most: a sheet opened again within the minute shows
 * the ones the loader keeps, rather than asking the box for every camera each time.
 */
const STILL_FRESH_MS = 60_000;

/**
 * The camera's name with a ▾ in the top bar of one camera's phone view, in the title's place
 *: there is no row of its own for the name. A press opens a
 * sheet of every camera as a tile, its name and its latest still, in two columns, the current
 * one marked; a press on another switches to it.
 */
export function CameraPicker({
  cameras,
  deleted = [],
  currentId,
  onPick,
  disabled = false,
}: CameraPickerProps) {
  const { t } = useTranslation();
  /** When the sheet opened (null while it is shut): each opening asks for the latest stills. */
  const [openedAt, setOpenedAt] = useState<number | null>(null);
  const current = [...cameras, ...deleted].find((camera) => camera.id === currentId);
  const name = current?.name ?? '';
  const close = () => {
    setOpenedAt(null);
  };

  return (
    <>
      <button
        type="button"
        className={styles.button}
        aria-label={t('cameraPicker.choose', { name })}
        aria-haspopup="dialog"
        aria-expanded={openedAt !== null}
        disabled={disabled}
        onClick={() => {
          setOpenedAt(Date.now());
        }}
      >
        <span className={styles.name}>{name}</span>
        <Icon icon={ChevronDown} size="sm" />
      </button>
      {openedAt !== null && (
        <BottomSheet title={t('cameraPicker.title')} onClose={close}>
          <ul className={styles.tiles}>
            {cameras.map((camera) => (
              <li key={camera.id}>
                <CameraTile
                  camera={camera}
                  current={camera.id === currentId}
                  atMs={openedAt}
                  onPress={() => {
                    close();
                    if (camera.id !== currentId) onPick(camera.id);
                  }}
                />
              </li>
            ))}
          </ul>
          {deleted.length > 0 && (
            <section className={styles.deleted} aria-label={t('cameraPicker.deleted')}>
              <h3 className={styles.deletedTitle}>{t('cameraPicker.deleted')}</h3>
              <ul className={styles.deletedList}>
                {deleted.map((camera) => (
                  <li key={camera.id}>
                    <button
                      type="button"
                      className={styles.tile}
                      aria-current={camera.id === currentId ? 'true' : undefined}
                      onClick={() => {
                        close();
                        if (camera.id !== currentId) onPick(camera.id);
                      }}
                    >
                      <span className={styles.tileName}>{camera.name}</span>
                    </button>
                  </li>
                ))}
              </ul>
            </section>
          )}
        </BottomSheet>
      )}
    </>
  );
}

function CameraTile({
  camera,
  current,
  atMs,
  onPress,
}: {
  camera: PickerCamera;
  current: boolean;
  atMs: number;
  onPress: () => void;
}) {
  const { t } = useTranslation();
  const api = useApi();
  const base = api.snapshotUrl(camera.id, STILL_WIDTH);
  // A new address each minute, as the zone editor's Refresh: the still is the latest.
  const minute = Math.floor(atMs / STILL_FRESH_MS);
  const url = `${base}${base.includes('?') ? '&' : '?'}fresh=${String(minute)}`;
  const offline = camera.status !== undefined && isUnreachable(camera.status);
  return (
    <button
      type="button"
      className={styles.tile}
      aria-label={offline ? t('cameraPicker.offlineName', { name: camera.name }) : camera.name}
      aria-current={current ? 'true' : undefined}
      data-offline={offline ? '' : undefined}
      onClick={onPress}
    >
      {/* The name is written under the slot: an empty slot does not say it again. */}
      <StillImage cameraName="" time={formatClock(atMs)} still={{ url, atMs }} />
      <span className={styles.tileName}>{camera.name}</span>
      {offline && camera.status !== undefined && (
        <span className={styles.tileState}>
          <StatusDot tone={statusDot(camera.status)} />
          {t('cameraPicker.offline')}
        </span>
      )}
    </button>
  );
}
