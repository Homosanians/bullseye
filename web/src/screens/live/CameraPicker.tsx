import { ChevronDown } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { BottomSheet } from '../../components/BottomSheet';
import { Icon } from '../../components/Icon';
import { StillImage } from '../../search/StillImage';
import { formatClock } from '../../time/boxTime';
import styles from './CameraPicker.module.css';

export interface CameraPickerProps {
  /** Every camera, in the grid's order. */
  cameras: { id: string; name: string }[];
  /** The camera open now. */
  currentId: string;
  /** Another camera is picked: the screen opens it as a swipe does. */
  onPick: (id: string) => void;
}

/** The still's width: two tiles side by side on a phone. */
const STILL_WIDTH = 320;

/**
 * The camera's name with a ▾ in the top bar of one camera's phone view, in the title's place
 *: there is no row of its own for the name. A press opens a
 * sheet of every camera as a tile, its name and its latest still, in two columns, the current
 * one marked; a press on another switches to it.
 */
export function CameraPicker({ cameras, currentId, onPick }: CameraPickerProps) {
  const { t } = useTranslation();
  /** When the sheet opened (null while it is shut): each opening asks for the latest stills. */
  const [openedAt, setOpenedAt] = useState<number | null>(null);
  const current = cameras.find((camera) => camera.id === currentId);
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
  camera: { id: string; name: string };
  current: boolean;
  atMs: number;
  onPress: () => void;
}) {
  const api = useApi();
  const base = api.snapshotUrl(camera.id, STILL_WIDTH);
  // A new address for each opening, as the zone editor's Refresh: the still is the latest.
  const url = `${base}${base.includes('?') ? '&' : '?'}fresh=${String(atMs)}`;
  return (
    <button
      type="button"
      className={styles.tile}
      aria-label={camera.name}
      aria-current={current ? 'true' : undefined}
      onClick={onPress}
    >
      <StillImage cameraName={camera.name} time={formatClock(atMs)} still={{ url, atMs }} />
      <span className={styles.tileName}>{camera.name}</span>
    </button>
  );
}
