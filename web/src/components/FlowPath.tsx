import { useId, type CSSProperties, type JSX } from 'react';
import { cx } from './cx';
import styles from './FlowPath.module.css';

export interface FlowStage {
  /** The stage's name: "Received". */
  label: string;
  /** Its figure, read at a glance: "25 fps". */
  value: string;
  /** One short line under the figure: "8.1 Mb/s sent". */
  detail: string;
  /** How much passes through it, in the unit of `max`; draws the band's height here. */
  rate: number;
  /** The colour of its edge; 'none' is a stage with nothing to judge. */
  state: 'ok' | 'warning' | 'problem' | 'none';
  /** Frames lost at this stage: a branch peels off the band here, with its label. */
  lost?: { rate: number; label: string };
}

export interface FlowPathProps {
  /** Names the path: "Detection path". */
  title: string;
  stages: readonly FlowStage[];
  /** The rate of a full band: what the camera sends. */
  max: number;
}

/* The band's own coordinates; the SVG stretches them to its box, and the text stays HTML. */
const WIDTH = 1000;
const HEIGHT = 100;
/* The band's centre line and its height at `max`; the room under it is for the lost branches. */
const MID = 30;
const BAND = 40;
/* Where a branch ends, level with its label's middle (the label is the last line of the box). */
const BRANCH_Y = 83;
/* The least height of a branch: a loss too small to scale still shows. */
const BRANCH_MIN = 3;
/* A stage's share of its column used to ease the band from one height to the next. */
const EASE = 0.12;
/*
 * Where a branch ends across its column, as a share of the column: the lost label starts there
 * (the style sheet reads it as --flow-branch-end), so the two never drift apart.
 */
const BRANCH_END = 0.27;

/** The word for a stage's edge colour, read instead of the colour; 'none' says nothing. */
const STATE_WORD: Record<FlowStage['state'], string | null> = {
  ok: 'ok',
  warning: 'warning',
  problem: 'problem',
  none: null,
};

/** A share of the full band, 0 when it cannot be scaled: never NaN. */
function share(rate: number, max: number): number {
  if (!(max > 0) || !Number.isFinite(rate) || !Number.isFinite(max)) return 0;
  return Math.min(1, Math.max(0, rate / max));
}

function n(value: number): string {
  return String(Math.round(value * 10) / 10);
}

/** One edge of the band: flat across each stage, eased into the next at the column's edge. */
function edge(points: readonly { x0: number; x1: number; y: number }[]): string {
  return points
    .map(({ x0, x1, y }, i) => {
      const previous = points[i - 1];
      if (!previous) return `M${n(x0)},${n(y)} L${n(x1)},${n(y)}`;
      const mid = (previous.x1 + x0) / 2;
      return `C${n(mid)},${n(previous.y)} ${n(mid)},${n(y)} ${n(x0)},${n(y)} L${n(x1)},${n(y)}`;
    })
    .join(' ');
}

interface Shape {
  band: string | null;
  branches: { key: number; d: string }[];
}

function shape(stages: readonly FlowStage[], max: number): Shape {
  const count = Math.max(1, stages.length);
  const column = WIDTH / count;
  const heights = stages.map((stage) => share(stage.rate, max) * BAND);
  const span = (i: number) => ({
    x0: i === 0 ? 0 : i * column + column * EASE,
    x1: i === count - 1 ? WIDTH : (i + 1) * column - column * EASE,
  });
  const top = heights.map((h, i) => ({ ...span(i), y: MID - h / 2 }));
  const bottom = heights
    .map((h, i) => ({ ...span(i), y: MID + h / 2 }))
    .reverse()
    .map(({ x0, x1, y }) => ({ x0: x1, x1: x0, y }));
  const band = heights.some((h) => h > 0)
    ? `${edge(top)} ${edge(bottom).replace(/^M/, 'L')} Z`
    : null;

  const branches = stages.flatMap((stage, i) => {
    if (!stage.lost) return [];
    const t = Math.max(BRANCH_MIN, share(stage.lost.rate, max) * BAND);
    const from = MID + (heights[i] ?? 0) / 2;
    const xa = i * column + column * 0.08;
    const xb = xa + column * 0.04 + (t / BAND) * column * 0.08;
    const xe = i * column + column * BRANCH_END;
    const low = BRANCH_Y + t / 2;
    const high = BRANCH_Y - t / 2;
    const d =
      `M${n(xa)},${n(from)} C${n(xa)},${n(low)} ${n(xa)},${n(low)} ${n(xe)},${n(low)} ` +
      `L${n(xe)},${n(high)} C${n(xb)},${n(high)} ${n(xb)},${n(high)} ${n(xb)},${n(from)} Z`;
    return [{ key: i, d }];
  });
  return { band, branches };
}

/**
 * How many columns a stage's lost label may take, from the end of its branch up to the next
 * stage that loses frames (or the box's end).
 */
function room(stages: readonly FlowStage[], i: number): number {
  const next = stages.findIndex((stage, j) => j > i && stage.lost);
  return (next === -1 ? stages.length : next) - i - BRANCH_END;
}

/**
 * One camera's frames from stage to stage (Camera, Received, then Recorded, or Decoded and
 * Analysed): a column per stage with its status edge, name, figure and detail, over a band whose
 * height is the rate passing through. Where frames are lost a branch peels off the band
 * downwards in the warning colour, its label beside it. When its own box is narrower than
 * 600 px the stages stack in two columns, the band hides and a lost label is a line with a
 * warning dot under its stage. The stages are a list named by the title, each with its state in
 * words for assistive technology; the band is a picture of the words and is hidden from it.
 */
export function FlowPath({ title, stages, max }: FlowPathProps): JSX.Element {
  const titleId = useId();
  const { band, branches } = shape(stages, max);
  const columns = {
    '--flow-stages': Math.max(1, stages.length),
    '--flow-branch-end': BRANCH_END,
  } as CSSProperties;
  return (
    <div className={styles.flowPath} style={columns}>
      <div id={titleId} className={styles.title}>
        {title}
      </div>
      <div className={styles.body}>
        <svg
          className={styles.band}
          viewBox={`0 0 ${String(WIDTH)} ${String(HEIGHT)}`}
          preserveAspectRatio="none"
          aria-hidden="true"
          focusable="false"
        >
          {band === null ? (
            <path
              className={styles.hairline}
              d={`M0,${String(MID)} L${String(WIDTH)},${String(MID)}`}
              vectorEffect="non-scaling-stroke"
            />
          ) : (
            <path className={styles.flow} d={band} />
          )}
          {branches.map(({ key, d }) => (
            <path key={key} className={styles.branch} d={d} />
          ))}
        </svg>
        <div className={styles.stages} role="list" aria-labelledby={titleId}>
          {stages.map((stage, i) => (
            <div key={i} role="listitem" className={cx(styles.stage, styles[stage.state])}>
              <span className={styles.label}>{stage.label}</span>
              {STATE_WORD[stage.state] !== null && (
                <span className="sr-only">{STATE_WORD[stage.state]}</span>
              )}
              <span className={styles.value}>{stage.value}</span>
              <span className={styles.detail}>{stage.detail}</span>
              {stage.lost && (
                <span
                  className={styles.lost}
                  style={{ '--flow-room': room(stages, i) } as CSSProperties}
                >
                  <span className={styles.dot} aria-hidden="true" />
                  {stage.lost.label}
                </span>
              )}
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
