import {
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type ReactNode,
} from 'react';
import { cx } from '../../components/cx';
import type { ZoomStore } from '../../video/zoomStore';
import { useTime, type TimeCell } from '../playback';
import { ReplayOverlay, type ReplayZone } from './ReplayOverlay';
import type { ReplayLayers } from './replayLayers';
import type { PlayerStream, ReplayTrace } from './replayTrace';
import styles from './replayStage.module.css';

interface Frame {
  left: number;
  top: number;
  width: number;
  height: number;
}

/**
 * The box over the big picture that a replay's overlay lies in: the picture's drawn frame (the
 * bars of `contain` and the crop of `cover` left out), moved and scaled with the digital zoom, so
 * a box's fractions land on the frame at every zoom (9a). Unlike the zone editor's host it never
 * holds the zoom: the picture is still zoomed and panned while a replay is on. It lies over the
 * picture region, so a reason's button is never a pan; the rest lets the pointer through.
 */
export function ReplayStageHost({
  store,
  className,
  children,
}: {
  store: ZoomStore;
  /** The picture region's own class, so the box takes the region's place at every layout. */
  className?: string;
  children: ReactNode;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [frame, setFrame] = useState<Frame | null>(null);

  useLayoutEffect(() => {
    const node = box.current;
    if (!node) return;
    const measure = () => {
      const view = store.get();
      const from = store.boxAt({ x: 0, y: 0 });
      const to = store.boxAt({ x: 1, y: 1 });
      const next = {
        left: view.x + view.scale * from.x,
        top: view.y + view.scale * from.y,
        width: view.scale * (to.x - from.x),
        height: view.scale * (to.y - from.y),
      };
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
    const unzoom = store.onChange(measure);
    // The video's own size comes with its first frame and changes with the stream: media events
    // do not bubble, so the tile hears them on the way down.
    const tile = node.parentElement;
    tile?.addEventListener('loadedmetadata', measure, true);
    tile?.addEventListener('resize', measure, true);
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);
    observer?.observe(node);
    return () => {
      unzoom();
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
    <div ref={box} className={cx(className, styles.stage)} data-testid="replay-stage">
      <div className={styles.frame} style={style}>
        {children}
      </div>
    </div>
  );
}

/**
 * The overlay of the frame the player shows: the trace's nearest frame to the picture's time on
 * the player's stream (the offset applied), drawn again as the picture's time moves.
 */
export function ReplayPicture({
  trace,
  version,
  time,
  playerStream,
  layers,
  zones,
}: {
  trace: ReplayTrace;
  /** The trace's version: the tracks' marks are read again when it grows. */
  version: number;
  time: TimeCell;
  playerStream: PlayerStream;
  layers: ReplayLayers;
  zones: readonly ReplayZone[];
}) {
  const at = useTime(time);
  // The tracks on the trace's own clock, for the confirmed and reported marks (9a).
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const tracks = useMemo(() => trace.series().tracks, [trace, version]);
  const frame = at === null ? null : trace.at(at, playerStream);
  return <ReplayOverlay frame={frame} layers={layers} zones={zones} tracks={tracks} />;
}
