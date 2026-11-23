import { Check } from 'lucide-react';
import { useMemo, type CSSProperties } from 'react';
import { useTranslation } from 'react-i18next';
import type { Zone } from '../../api/types';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { kindLabel } from '../../events/eventWords';
import { labelPoint } from '../zones/polygon';
import { decodeCells, frameBoxes, trackStateAt, type OverlayBox } from './overlayLayout';
import type { ReplayLayers } from './replayLayers';
import type { FrameTrace, StripTrack } from './replayTrace';
import { codeWords } from './replayWords';
import styles from './replayOverlay.module.css';

/** A zone as the overlay draws it: its outline and its name (never its id). */
export type ReplayZone = Pick<Zone, 'id' | 'name' | 'kind' | 'points'>;

export interface ReplayOverlayProps {
  /** The frame the player shows (`ReplayTrace.at`), or null between frames and before the replay got there. */
  frame: FrameTrace | null;
  layers: ReplayLayers;
  /** The camera's zones. */
  zones: readonly ReplayZone[];
  /**
   * The tracks in the trace's own time (`trace.series()`, the stream read), for the confirmed and
   * reported marks; without them a track shows its number only.
   */
  tracks?: readonly StripTrack[];
}

const percent = (fraction: number) => `${String(Math.round(fraction * 10_000) / 100)}%`;

/** Near an edge of the picture, a box's words go inside it instead of past the edge. */
const EDGE = 0.08;
/** A box starting this far right has its words end at its right edge. */
const RIGHT_EDGE = 0.7;

const placeOf = (box: OverlayBox['box']): CSSProperties => ({
  left: percent(box.x1),
  top: percent(box.y1),
  width: percent(Math.max(0, box.x2 - box.x1)),
  height: percent(Math.max(0, box.y2 - box.y1)),
});

/** Where a box's words go when it lies at an edge of the picture. */
const edgesOf = (box: OverlayBox['box']) => ({
  'data-top': box.y1 < EDGE ? '' : undefined,
  'data-bottom': box.y2 > 1 - EDGE ? '' : undefined,
  'data-right': box.x1 > RIGHT_EDGE ? '' : undefined,
});

/** The zones' outlines and the places of their names, worked out once per set of zones. */
function useZoneShapes(zones: readonly ReplayZone[]) {
  return useMemo(
    () =>
      zones.map((zone) => ({
        id: zone.id,
        name: zone.name,
        kind: zone.kind,
        points: zone.points.map((point) => `${String(point.x)},${String(point.y)}`).join(' '),
        at: labelPoint(zone.points),
      })),
    [zones],
  );
}

/**
 * What the pipeline did with one frame, over the player's picture (Analysis replay, 9a): motion
 * as a light heat area on its 16 by 9 cells, each kept box in a solid line with the label and
 * score on it, each dropped box dashed and muted with its label and score on it too and its reason
 * in words on hover or a tap, weak detections dotted the same way (their own layer, off by default; on, each replaces the camera tracker's
 * dashed twin), track numbers with their confirmed and reported marks, and the zones as outlines
 * with their names. Each layer has its toggle.
 *
 * It fills the box it is given: the host puts it in the picture's drawn frame (the video's box
 * after letterboxing and zoom), so a box's fractions land on the frame. Only the boxes with a
 * reason take the pointer; the picture's zoom, pan and double-click pass through the rest. Each of
 * those boxes is a button reached by Tab, its name the label and score, its reason its
 * description, so a paused frame reads out by keyboard and screen reader.
 */
export function ReplayOverlay({ frame, layers, zones, tracks = [] }: ReplayOverlayProps) {
  const { t, i18n } = useTranslation('core');
  // A privacy mask is no outline to switch off: it is blacked out over everything, boxes too ("a
  // privacy mask over everything").
  const places = useMemo(() => zones.filter((zone) => zone.kind !== 'privacy_mask'), [zones]);
  const privacy = useZoneShapes(
    useMemo(() => zones.filter((zone) => zone.kind === 'privacy_mask'), [zones]),
  );
  const shapes = useZoneShapes(places);
  const cells = layers.motion ? decodeCells(frame?.motion?.cells) : [];
  // Kept boxes last, so where their words meet a dropped or weak box's they stay on top, by the
  // page's order alone: no z-index, so the privacy masks drawn after them still cover them all.
  const boxes =
    frame === null
      ? []
      : [...frameBoxes(frame, { weak: layers.weak })].sort(
          (a, b) => Number(a.kind === 'kept') - Number(b.kind === 'kept'),
        );
  const scores = useMemo(
    () =>
      new Intl.NumberFormat(i18n.language, { minimumFractionDigits: 2, maximumFractionDigits: 2 }),
    [i18n.language],
  );
  const boxWords = (drawn: OverlayBox) =>
    t('analysisReplay.overlay.box', {
      label: kindLabel(drawn.box.label),
      score: scores.format(drawn.box.score),
    });

  const trackTag = (drawn: OverlayBox, weak: boolean) => {
    if (!layers.tracks || drawn.track === 0 || frame === null) return null;
    const state = trackStateAt(tracks, drawn.track, weak, frame.atMs);
    const name = weak
      ? t('analysisReplay.overlay.weakTrackNumber', { number: drawn.track })
      : t('analysisReplay.overlay.trackNumber', { number: drawn.track });
    return (
      <span className={styles.trackTag}>
        {name}
        {state.confirmed && (
          <span data-mark="confirmed" className={styles.mark}>
            <Icon icon={Check} size="xs" />
            <span className="sr-only">{t('analysisReplay.track.confirmed')}</span>
          </span>
        )}
        {state.reported && (
          // The strip's report mark: a dot.
          <span data-mark="reported" className={styles.mark}>
            <span className={styles.reportDot} />
            <span className="sr-only">{t('analysisReplay.track.reported')}</span>
          </span>
        )}
      </span>
    );
  };

  return (
    <div className={styles.overlay} role="group" aria-label={t('analysisReplay.overlay.name')}>
      {cells.length > 0 && (
        <div className={styles.motion} aria-hidden="true">
          {cells.map(({ column, row }) => (
            <span
              key={`${String(column)}-${String(row)}`}
              data-cell=""
              className={styles.cell}
              style={{ gridColumn: String(column + 1), gridRow: String(row + 1) }}
            />
          ))}
        </div>
      )}
      {layers.zones && shapes.length > 0 && (
        <>
          <svg
            className={styles.zones}
            viewBox="0 0 1 1"
            preserveAspectRatio="none"
            aria-hidden="true"
          >
            {shapes.map((zone) => (
              <g key={zone.id} data-zone="" data-kind={zone.kind}>
                <polygon
                  className={styles.zoneLine}
                  points={zone.points}
                  vectorEffect="non-scaling-stroke"
                />
              </g>
            ))}
          </svg>
          {shapes.map((zone) => (
            <span
              key={zone.id}
              className={styles.zoneName}
              style={{ left: percent(zone.at.x), top: percent(zone.at.y) }}
            >
              {zone.name}
            </span>
          ))}
        </>
      )}
      {boxes.map((drawn) => {
        if (drawn.kind === 'kept') {
          if (!layers.detector) {
            // The tracks layer alone: the number where the track is, with no box.
            const tag = trackTag(drawn, false);
            return tag === null ? null : (
              <span
                key={drawn.key}
                className={styles.trackOnly}
                style={placeOf(drawn.box)}
                {...edgesOf(drawn.box)}
              >
                {tag}
              </span>
            );
          }
          return (
            <div
              key={drawn.key}
              data-box="kept"
              data-line="solid"
              className={styles.box}
              style={placeOf(drawn.box)}
              {...edgesOf(drawn.box)}
            >
              <span className={styles.tag} data-tag="kept">
                {boxWords(drawn)}
              </span>
              {trackTag(drawn, false)}
            </div>
          );
        }
        if (drawn.kind === 'dropped' && !layers.dropped) return null;
        const reason = codeWords(t, drawn.stage, drawn.code);
        return (
          <div
            key={drawn.key}
            data-box={drawn.kind}
            data-line={drawn.kind === 'dropped' ? 'dashed' : 'dotted'}
            className={drawn.kind === 'dropped' ? styles.dropped : styles.weak}
            style={placeOf(drawn.box)}
            {...edgesOf(drawn.box)}
          >
            {/* Its label and score on its line as on a kept box, in its own muted line; the button's name says them to a screen reader. */}
            <span className={styles.tag} data-tag="muted" aria-hidden="true">
              {boxWords(drawn)}
            </span>
            {/* The name says the box; the reason is said once, as its description. */}
            <InfoTip area about={kindLabel(drawn.box.label)} buttonLabel={boxWords(drawn)}>
              {reason}
            </InfoTip>
            {drawn.kind === 'weak' && trackTag(drawn, true)}
          </div>
        );
      })}
      {privacy.length > 0 && (
        <svg
          className={styles.privacy}
          viewBox="0 0 1 1"
          preserveAspectRatio="none"
          aria-hidden="true"
          data-testid="replay-privacy"
        >
          {privacy.map((mask) => (
            <polygon
              key={mask.id}
              className={styles.privacyShape}
              points={mask.points}
              vectorEffect="non-scaling-stroke"
            />
          ))}
        </svg>
      )}
    </div>
  );
}
