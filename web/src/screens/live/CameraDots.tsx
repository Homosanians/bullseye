import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import styles from '../screens.module.css';
import { useCameraSwipe } from './useCameraSwipe';

/** Past this many cameras the dots are too many to read: the position is spoken instead. */
export const MAX_CAMERA_DOTS = 9;
/** How long the dots stay after a switch or a drag. */
export const DOTS_SHOWN_MS = 1500;

/**
 * The swipe between cameras on the large picture of a phone held upright, and its dots. Rendered
 * inside the camera's tile (`stage.swipe`), so a switch mounts a new one on the next camera's
 * picture; its state is its own, and a drag never renders the whole Live screen.
 */
export function CameraSwipe({
  ids,
  current,
  enabled,
  onSwitch,
}: {
  ids: string[];
  current: string;
  enabled: boolean;
  onSwitch: (id: string) => boolean;
}) {
  const root = useRef<HTMLSpanElement>(null);
  const picture = useRef<HTMLElement | null>(null);
  // The tile's picture region: the one that takes the zoom, and now the swipe.
  useLayoutEffect(() => {
    picture.current =
      root.current?.closest('figure')?.querySelector<HTMLElement>('[data-zoomable]') ?? null;
  }, []);
  const { offset, settling } = useCameraSwipe(picture, { ids, current, enabled, onSwitch });

  // The picture follows the finger; it moves only while dragged or settling, then has no
  // translate at all (no stacking context over the zoom's and PTZ's layers).
  useEffect(() => {
    const region = picture.current;
    if (!region) return;
    if (offset === 0 && !settling) {
      region.style.removeProperty('translate');
      region.removeAttribute('data-swipe');
      return;
    }
    region.style.translate = `${String(offset)}px 0`;
    if (settling) region.setAttribute('data-swipe', '');
    else region.removeAttribute('data-swipe');
  }, [offset, settling]);
  useEffect(() => {
    const region = picture.current;
    return () => {
      region?.style.removeProperty('translate');
      region?.removeAttribute('data-swipe');
    };
  }, []);

  // Shown when the camera opens (a switch) and while dragged; gone 1.5 s after.
  const dragging = offset !== 0;
  const [shown, setShown] = useState(true);
  if (dragging && !shown) setShown(true);
  useEffect(() => {
    if (dragging || !shown) return;
    const timer = setTimeout(() => {
      setShown(false);
    }, DOTS_SHOWN_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [dragging, shown]);

  return (
    <span ref={root} className={styles.cameraSwipe}>
      {enabled && (
        <CameraDots count={ids.length} index={ids.indexOf(current)} visible={shown || dragging} />
      )}
    </span>
  );
}

/**
 * Where the camera shown is among all of them, at the picture's foot on a phone held upright:
 * a dot per camera in the grid's order, the current one filled. They show
 * after a swipe or a switch and fade; past nine cameras only a screen reader hears the position.
 */
export function CameraDots({
  count,
  index,
  visible,
}: {
  count: number;
  index: number;
  visible: boolean;
}) {
  const { t } = useTranslation();
  const position = t('cameraDots.position', { index: index + 1, count });
  const spoken = count > MAX_CAMERA_DOTS && index >= 0;
  // A new camera mounts these dots anew: the live region comes empty and its words a moment
  // after, so that a screen reader hears them as a change.
  const [said, setSaid] = useState('');
  useEffect(() => {
    if (!spoken) return;
    const timer = setTimeout(() => {
      setSaid(position);
    }, 0);
    return () => {
      clearTimeout(timer);
    };
  }, [spoken, position]);
  if (count < 2 || index < 0) return null;
  // Past nine, said as the camera changes (a polite live region), never drawn.
  if (spoken) {
    return (
      <span className="sr-only" role="status" aria-live="polite">
        {said}
      </span>
    );
  }
  return (
    <ol className={styles.cameraDots} aria-label={position} data-shown={visible ? '' : undefined}>
      {Array.from({ length: count }, (_, at) => (
        <li
          key={at}
          className={styles.cameraDot}
          aria-current={at === index ? 'true' : undefined}
        />
      ))}
    </ol>
  );
}
