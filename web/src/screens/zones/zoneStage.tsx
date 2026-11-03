import {
  createContext,
  useCallback,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
} from 'react';
import { cx } from '../../components/cx';
import type { ZoomStore } from '../../video/zoomStore';
import styles from './zones.module.css';

/**
 * The big picture of the one-camera view as a second host of the zone editor (
 * "see zones on full viewport"). The camera view provides it while the camera's panel is open; the
 * editor in the panel says when its Zones tab is open, and the picture then lays out a box over the
 * drawn frame of the video, into which the editor draws its canvas. One editor, two hosts: the
 * zones, the chosen zone and its corner stay the editor's, wherever the canvas is drawn.
 */
export interface ZoneStage {
  /** True while the editor is open (the panel's Zones tab): the picture lays out the box. */
  editing: boolean;
  setEditing: (on: boolean) => void;
  /** The box over the drawn frame of the picture, or null while it is not laid out. */
  host: HTMLElement | null;
  setHost: (element: HTMLElement | null) => void;
}

export const ZoneStageContext = createContext<ZoneStage | null>(null);

/** The stage's state, for the screen that provides it (the camera view). */
export function useZoneStageState(): ZoneStage {
  const [editing, setEditingState] = useState(false);
  const [host, setHostState] = useState<HTMLElement | null>(null);
  const setEditing = useCallback((on: boolean) => {
    setEditingState(on);
  }, []);
  const setHost = useCallback((element: HTMLElement | null) => {
    setHostState(element);
  }, []);
  return useMemo(
    () => ({ editing, setEditing, host, setHost }),
    [editing, setEditing, host, setHost],
  );
}

interface Frame {
  left: number;
  top: number;
  width: number;
  height: number;
}

/**
 * The box over the big picture that the zone editor draws into, while it is open. It lies over
 * the picture region (not inside its zoom layer, so a drag on a corner is never a pan or a PTZ
 * click), and the frame inside it is where the video is drawn under `liveview.fit`: the bars of
 * `contain` and the crop of `cover` are left out, so a corner lands on the same share of the
 * picture as in the panel's small box. The digital zoom is held at 1× meanwhile.
 */
export function ZoneStageHost({
  store,
  onHost,
  className,
}: {
  store: ZoomStore;
  /** Takes the frame, for the editor to draw into (`ZoneStage.setHost`). */
  onHost: (element: HTMLElement | null) => void;
  /** The picture region's own class, so the box takes the region's place at every layout. */
  className?: string;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [frame, setFrame] = useState<Frame | null>(null);

  useLayoutEffect(() => {
    store.lock(true);
    return () => {
      store.lock(false);
    };
  }, [store]);

  useLayoutEffect(() => {
    const node = box.current;
    if (!node) return;
    const measure = () => {
      const from = store.boxAt({ x: 0, y: 0 });
      const to = store.boxAt({ x: 1, y: 1 });
      const next = { left: from.x, top: from.y, width: to.x - from.x, height: to.y - from.y };
      setFrame((was) =>
        was !== null &&
        was.left === next.left &&
        was.top === next.top &&
        was.width === next.width &&
        was.height === next.height
          ? was
          : next,
      );
    };
    measure();
    // The video's own size comes with its first frame and changes with the stream: media events
    // do not bubble, so the tile hears them on the way down.
    const tile = node.parentElement;
    tile?.addEventListener('loadedmetadata', measure, true);
    tile?.addEventListener('resize', measure, true);
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);
    observer?.observe(node);
    return () => {
      tile?.removeEventListener('loadedmetadata', measure, true);
      tile?.removeEventListener('resize', measure, true);
      observer?.disconnect();
    };
  }, [store]);

  const style: CSSProperties | undefined =
    frame === null || frame.width <= 0 || frame.height <= 0
      ? undefined
      : { left: frame.left, top: frame.top, width: frame.width, height: frame.height };
  return (
    <div ref={box} className={cx(className, styles.zoneStage)} data-testid="zone-stage">
      <div ref={onHost} className={styles.zoneStageFrame} style={style} />
    </div>
  );
}
