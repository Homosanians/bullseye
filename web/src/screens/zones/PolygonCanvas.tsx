import {
  useLayoutEffect,
  useRef,
  useState,
  type CSSProperties,
  type KeyboardEvent,
  type PointerEvent,
} from 'react';
import type { ZonePoint } from '../../api/types';
import { cx } from '../../components/cx';
import {
  addCorner,
  HANDLE_MIN_PX,
  labelPoint,
  LONG_PRESS_MS,
  moveCorner,
  movePolygon,
  nearestEdge,
  removeCorner,
  snapPoint,
  TAP_SLOP_PX,
  type PictureSize,
  type Snap,
} from './polygon';
import { zoneColour, type EditZone } from './zoneDraft';
import styles from './zones.module.css';

/** One arrow key moves a corner this far (a hundredth of the picture); with Shift, five times. */
const KEY_STEP = 0.01;

export interface PolygonCanvasProps {
  zones: readonly EditZone[];
  selected: string | null;
  /** The chosen corner of the chosen zone, for "Remove corner". */
  corner: number | null;
  onSelect: (key: string) => void;
  onCorner: (index: number | null) => void;
  onPoints: (key: string, points: readonly ZonePoint[]) => void;
  /** The snapshot as an object address, or null while there is none. */
  picture: string | null;
  /** What the picture is of, for a screen reader. */
  alt: string;
  /** Words over the empty picture ("No picture yet"). */
  empty: string;
  describedBy?: string;
  invalid?: boolean;
  /**
   * Drawn over the big picture of the camera view: it fills the frame it is given (the video's
   * drawn frame) and shows the video through it, unless it has a picture to show or (`empty`)
   * words saying why there is none, which cover the video.
   */
  overlay?: boolean;
}

interface Drag {
  pointerId: number;
  key: string;
  /** The corner dragged; null for the whole polygon. */
  index: number | null;
  startX: number;
  startY: number;
  start: ZonePoint;
  points: readonly ZonePoint[];
  moved: boolean;
  timer: ReturnType<typeof setTimeout> | null;
}

const nameOf = (zone: EditZone) => (zone.name.trim() === '' ? 'the unnamed zone' : zone.name);

/**
 * The camera's picture with its zones over it: each zone a translucent polygon in its colour with
 * its name written on it, so no zone is told by colour alone. The chosen zone's corners are
 * handles of `--size-touch` (at least 44 px) at every pointer, kept inside the picture. Pointer
 * events serve the mouse, a pen and a finger alike: drag a corner, or the zone by its inside; tap
 * an edge for a new corner; hold a corner to remove it. Arrow keys move a focused corner and
 * Delete removes it. A dragged corner snaps to another zone's or mask's corner, else
 * its edge, else the picture's edge, within `SNAP_PX`, a ring showing where before it is let go;
 * holding Alt places it freely.
 */
export function PolygonCanvas({
  zones,
  selected,
  corner,
  onSelect,
  onCorner,
  onPoints,
  picture,
  alt,
  empty,
  describedBy,
  invalid = false,
  overlay = false,
}: PolygonCanvasProps) {
  const box = useRef<HTMLDivElement>(null);
  const drag = useRef<Drag | null>(null);
  const [size, setSize] = useState<PictureSize>({ width: 0, height: 0 });
  const [handle, setHandle] = useState(HANDLE_MIN_PX);
  const [aspect, setAspect] = useState<number | null>(null);
  // Where the dragged corner snaps, while it does: the ring drawn there.
  const [snap, setSnap] = useState<Snap | null>(null);

  useLayoutEffect(() => {
    const node = box.current;
    if (!node) return;
    const measure = () => {
      const rect = node.getBoundingClientRect();
      setSize((was) =>
        was.width === rect.width && was.height === rect.height
          ? was
          : { width: rect.width, height: rect.height },
      );
      const token = Number.parseFloat(getComputedStyle(node).getPropertyValue('--size-touch'));
      setHandle(Number.isFinite(token) ? Math.max(token, HANDLE_MIN_PX) : HANDLE_MIN_PX);
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(node);
    return () => {
      observer.disconnect();
    };
  }, []);

  const toUnit = (event: { clientX: number; clientY: number }): ZonePoint => {
    const rect = box.current?.getBoundingClientRect();
    if (!rect || rect.width === 0 || rect.height === 0) return { x: 0, y: 0 };
    return {
      x: (event.clientX - rect.left) / rect.width,
      y: (event.clientY - rect.top) / rect.height,
    };
  };

  const stop = () => {
    const was = drag.current;
    if (was?.timer) clearTimeout(was.timer);
    drag.current = null;
    setSnap(null);
  };

  const begin = (event: PointerEvent, zone: EditZone, index: number | null): Drag => {
    event.currentTarget.setPointerCapture(event.pointerId);
    const started: Drag = {
      pointerId: event.pointerId,
      key: zone.key,
      index,
      startX: event.clientX,
      startY: event.clientY,
      start: toUnit(event),
      points: zone.points,
      moved: false,
      timer: null,
    };
    drag.current = started;
    return started;
  };

  const follow = (event: PointerEvent) => {
    const now = drag.current;
    if (now?.pointerId !== event.pointerId) return;
    if (!now.moved) {
      const far = Math.hypot(event.clientX - now.startX, event.clientY - now.startY);
      if (far < TAP_SLOP_PX) return;
      now.moved = true;
      if (now.timer) clearTimeout(now.timer);
      now.timer = null;
    }
    const at = toUnit(event);
    if (now.index === null) {
      onPoints(now.key, movePolygon(now.points, at.x - now.start.x, at.y - now.start.y));
      return;
    }
    // A corner snaps to the other shapes' corners and edges, or the picture's edge; Alt places it freely.
    const others = zones.filter((zone) => zone.key !== now.key).map((zone) => zone.points);
    const snapped = event.altKey ? null : snapPoint(at, others, size);
    setSnap(snapped);
    onPoints(now.key, moveCorner(now.points, now.index, snapped?.point ?? at));
  };

  const shapeDown = (event: PointerEvent<SVGPolygonElement>, zone: EditZone) => {
    if (event.button !== 0) return;
    event.preventDefault();
    if (zone.key !== selected) {
      onSelect(zone.key);
      onCorner(null);
    }
    begin(event, zone, null);
  };

  const shapeUp = (event: PointerEvent<SVGPolygonElement>, zone: EditZone) => {
    const was = drag.current;
    stop();
    if (was?.pointerId !== event.pointerId || was.moved || zone.key !== selected) return;
    // A tap on an edge of the chosen zone: a corner there.
    const edge = nearestEdge(zone.points, was.start, size);
    if (edge === null) return;
    const points = addCorner(zone.points, edge.edge, was.start);
    if (points === zone.points) return;
    onPoints(zone.key, points);
    onCorner(edge.edge + 1);
  };

  const handleDown = (event: PointerEvent<HTMLButtonElement>, zone: EditZone, index: number) => {
    if (event.button !== 0) return;
    onCorner(index);
    const started = begin(event, zone, index);
    // Held still: the corner goes (a triangle keeps its three).
    started.timer = setTimeout(() => {
      if (drag.current !== started || started.moved) return;
      stop();
      const points = removeCorner(zone.points, index);
      if (points === zone.points) return;
      onPoints(zone.key, points);
      onCorner(null);
    }, LONG_PRESS_MS);
  };

  const handleKey = (event: KeyboardEvent<HTMLButtonElement>, zone: EditZone, index: number) => {
    const step = event.shiftKey ? KEY_STEP * 5 : KEY_STEP;
    const point = zone.points[index];
    if (!point) return;
    const moves: Record<string, ZonePoint> = {
      ArrowLeft: { x: point.x - step, y: point.y },
      ArrowRight: { x: point.x + step, y: point.y },
      ArrowUp: { x: point.x, y: point.y - step },
      ArrowDown: { x: point.x, y: point.y + step },
    };
    const to = moves[event.key];
    if (to) {
      event.preventDefault();
      onPoints(zone.key, moveCorner(zone.points, index, to));
      return;
    }
    if (event.key === 'Delete' || event.key === 'Backspace') {
      event.preventDefault();
      const points = removeCorner(zone.points, index);
      if (points !== zone.points) {
        onPoints(zone.key, points);
        onCorner(null);
      }
    }
  };

  // The chosen zone is drawn last, over the others, so its edges and inside take the pointer.
  const ordered = [
    ...zones.filter((zone) => zone.key !== selected),
    ...zones.filter((zone) => zone.key === selected),
  ];
  const chosen = zones.find((zone) => zone.key === selected) ?? null;
  const px = (point: ZonePoint) => ({ x: point.x * size.width, y: point.y * size.height });
  /** A handle's box, kept inside the picture; the dot inside it sits on the corner itself. */
  const place = (at: number, length: number) =>
    Math.min(Math.max(at - handle / 2, 0), Math.max(0, length - handle));

  return (
    <div
      ref={box}
      role="group"
      aria-label="Zones on the picture"
      aria-describedby={describedBy}
      className={cx(
        styles.zoneCanvas,
        overlay && styles.zoneCanvasOverlay,
        invalid && styles.zoneCanvasInvalid,
      )}
      style={aspect === null || overlay ? undefined : { aspectRatio: String(aspect) }}
      // Over the big picture with no picture of its own to show, and words instead: it covers the video.
      data-covered={overlay && picture === null && empty !== '' ? '' : undefined}
      onContextMenu={(event) => {
        // A finger held on a corner removes it; the browser's menu would take the press.
        event.preventDefault();
      }}
    >
      {picture === null ? (
        (!overlay || empty !== '') && <span className={styles.zoneEmpty}>{empty}</span>
      ) : (
        <img
          className={styles.zonePicture}
          src={picture}
          alt={alt}
          draggable={false}
          onLoad={(event) => {
            const image = event.currentTarget;
            if (image.naturalWidth > 0 && image.naturalHeight > 0) {
              setAspect(image.naturalWidth / image.naturalHeight);
            }
          }}
        />
      )}
      <svg className={styles.zoneShapes} aria-hidden="true">
        {ordered.map((zone) => {
          const points = zone.points
            .map((point) => `${String(px(point).x)},${String(px(point).y)}`)
            .join(' ');
          return (
            <g
              key={zone.key}
              style={{ '--zone-color': zoneColour(zone.color) } as CSSProperties}
              className={cx(
                styles.zoneGroup,
                zone.kind !== 'zone' && styles.zoneMasked,
                zone.kind === 'privacy_mask' && styles.zonePrivacy,
                zone.key === selected && styles.zoneChosen,
              )}
            >
              <polygon className={styles.zoneShape} points={points} />
              <polygon
                className={styles.zoneHit}
                data-zone={zone.key}
                points={points}
                onPointerDown={(event) => {
                  shapeDown(event, zone);
                }}
                onPointerMove={follow}
                onPointerUp={(event) => {
                  shapeUp(event, zone);
                }}
                onPointerCancel={stop}
              />
            </g>
          );
        })}
      </svg>
      {zones.map((zone) => {
        const at = px(labelPoint(zone.points));
        return (
          <span
            key={zone.key}
            className={styles.zoneLabel}
            style={{ left: at.x, top: at.y }}
            data-chosen={zone.key === selected ? '' : undefined}
          >
            {zone.name.trim() === '' ? 'Unnamed' : zone.name}
          </span>
        );
      })}
      {snap !== null && (
        <span
          className={styles.zoneSnapRing}
          style={{ left: px(snap.point).x, top: px(snap.point).y }}
          data-snap={snap.to}
          aria-hidden="true"
        />
      )}
      {chosen?.points.map((point, index) => {
        const at = px(point);
        const left = place(at.x, size.width);
        const top = place(at.y, size.height);
        return (
          <button
            // The corners of one zone, by place: a removed corner renumbers the rest.
            key={`${chosen.key}-${String(index)}`}
            type="button"
            className={styles.zoneHandle}
            style={
              {
                left,
                top,
                '--zone-color': zoneColour(chosen.color),
                '--dot-x': `${String(at.x - left)}px`,
                '--dot-y': `${String(at.y - top)}px`,
              } as CSSProperties
            }
            aria-label={`Corner ${String(index + 1)} of ${nameOf(chosen)}`}
            aria-pressed={corner === index}
            onPointerDown={(event) => {
              handleDown(event, chosen, index);
            }}
            onPointerMove={follow}
            onPointerUp={stop}
            onPointerCancel={stop}
            onKeyDown={(event) => {
              handleKey(event, chosen, index);
            }}
            onFocus={() => {
              onCorner(index);
            }}
          />
        );
      })}
    </div>
  );
}
