import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import type { DeletedCamera, Device } from '../../api/types';
import { liveHref } from '../liveAddress';
import styles from './DeletedCameras.module.css';

/**
 * A deleted camera whose footage is kept, as the one-camera view in Playback takes a camera: its
 * name as it was, both streams, nothing live. Only while the address opens it; it is never a tile
 * of the grid, of live, or of a saved view.
 */
export function deletedDevice(camera: DeletedCamera): Device {
  const stream = (role: 'main' | 'sub') => ({
    role,
    state: 'stopped' as const,
    codec: null,
    width: null,
    height: null,
    frameRate: null,
    gopSeconds: null,
    bitrateKbps: null,
  });
  return {
    id: camera.cameraId,
    kind: 'camera',
    name: camera.name ?? camera.cameraId,
    status: 'unknown',
    model: '',
    address: '',
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'never',
    recordedStreams: 'both',
    streams: [stream('main'), stream('sub')],
  };
}

/**
 * Playback's "Deleted cameras": the deleted cameras whose footage is kept and
 * that the user may play back, under the grid, each a link to its one-camera view at the grid's
 * moment. For playback and export only: no live, PTZ or settings. Nothing when there is none.
 */
export function DeletedCamerasGroup({ cameras, at }: { cameras: DeletedCamera[]; at: number }) {
  const { t } = useTranslation('core');
  const title = useId();
  if (cameras.length === 0) return null;
  return (
    <section className={styles.group} aria-labelledby={title}>
      <h2 id={title} className={styles.title}>
        {t('deletedCameras.title')}
      </h2>
      <ul className={styles.list}>
        {cameras.map((camera) => (
          <li key={camera.cameraId}>
            <a className={styles.link} href={liveHref(camera.cameraId, at)}>
              {camera.name ?? camera.cameraId}
            </a>
          </li>
        ))}
      </ul>
    </section>
  );
}
