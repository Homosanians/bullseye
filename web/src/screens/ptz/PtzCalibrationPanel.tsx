import { X } from 'lucide-react';
import { useEffect, useId, useLayoutEffect, useRef } from 'react';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import styles from './ptz.module.css';
import type { PtzCalibration } from './usePtzCalibration';

const percent = (share: number) => `${String(Math.round(share * 100))}%`;

/** The words of a step, short and plain: what happens, or where to click. */
function stepText(phase: PtzCalibration['phase']): string {
  switch (phase.kind) {
    case 'starting':
      return 'Getting the camera ready…';
    case 'ready':
      return 'Bullseye turns the camera and measures the turn from the picture.';
    case 'measuring':
      return phase.stage === 1 ? 'Measuring the turn from the picture…' : 'Fine measurement…';
    case 'returning':
      return 'Turning the camera back…';
    case 'mark':
      return phase.at === null
        ? 'Click something easy to recognise.'
        : 'Turn the camera, or click something else.';
    case 'find':
      return 'Click the same thing again.';
    case 'done':
      return `The picture spans ${percent(phase.pan)} of the pan range and ${percent(phase.tilt)} of the tilt range.`;
    case 'failed':
      return 'The calibration could not go on.';
  }
}

/** Which of the two turns this is, under the step. */
function axisText(phase: PtzCalibration['phase']): string | null {
  if (phase.kind === 'starting' || phase.kind === 'done' || phase.kind === 'failed') return null;
  return phase.axis === 'pan' ? '1 of 2: left and right' : '2 of 2: up and down';
}

/**
 * The guide of the click-to-move calibration, docked along the left edge of the picture where the presets window is (never text
 * over the picture: the mark of the thing the person clicked is the only one there). What a step came to, or the box's words for
 * a failure, is its message line.
 */
export function PtzCalibrationPanel({ calibration }: { calibration: PtzCalibration }) {
  const heading = useId();
  const { phase, pending } = calibration;
  const axis = axisText(phase);
  const root = useRef<HTMLElement>(null);
  const actions = useRef<HTMLDivElement>(null);
  /** The step whose button had the focus last: a new step moves it on. */
  const focused = useRef<string | null>(null);
  const key =
    phase.kind === 'starting' || phase.kind === 'done' || phase.kind === 'failed'
      ? phase.kind
      : `${phase.kind}:${phase.axis}${phase.kind === 'mark' && phase.at !== null ? ':marked' : ''}`;
  // The focus goes to the button of each step as it comes, and back to it when it fell to the page (a button turned pending).
  useEffect(() => {
    const now = document.activeElement;
    if (focused.current === key && now !== null && now !== document.body) return;
    const button = actions.current?.querySelector<HTMLButtonElement>('button:not(:disabled)');
    if (button) {
      button.focus();
      focused.current = key;
    } else {
      root.current?.focus();
    }
  }, [key, pending]);
  return (
    <aside
      ref={root}
      tabIndex={-1}
      className={`${styles.ptzPanel} ${styles.ptzCalibrationPanel}`}
      aria-labelledby={heading}
      data-testid="ptz-calibration"
    >
      <div className={styles.ptzPanelHead}>
        <h3 id={heading} className={styles.ptzPanelTitle}>
          Calibrate click to move
        </h3>
        {phase.kind !== 'done' && (
          <button
            type="button"
            className={styles.ptzPanelClose}
            aria-label="Cancel calibration"
            onClick={calibration.cancel}
          >
            <Icon icon={X} size="sm" />
          </button>
        )}
      </div>
      <div className={styles.ptzPresets}>
        <p className={styles.ptzCalibrationStep} aria-live="polite">
          {stepText(phase)}
        </p>
        {axis !== null && <p className={styles.ptzHint}>{axis}</p>}
        <Status className={styles.ptzResult}>{calibration.message}</Status>
        <div ref={actions} className={styles.ptzPresetsActions}>
          {(phase.kind === 'ready' || phase.kind === 'mark') && (
            <Button
              variant="primary"
              disabled={pending || (phase.kind === 'mark' && phase.at === null)}
              onClick={calibration.turn}
            >
              Turn the camera
            </Button>
          )}
          {phase.kind === 'find' && (
            <Button disabled={pending || !calibration.canTurnLess} onClick={calibration.turnLess}>
              I can’t find it
            </Button>
          )}
          {phase.kind === 'failed' && phase.restart && (
            <Button variant="primary" disabled={pending} onClick={calibration.restart}>
              Start again
            </Button>
          )}
          {phase.kind === 'done' ? (
            <Button variant="primary" onClick={calibration.finish}>
              Done
            </Button>
          ) : (
            <Button onClick={calibration.cancel}>
              {phase.kind === 'failed' ? 'Close' : 'Cancel'}
            </Button>
          )}
        </div>
      </div>
    </aside>
  );
}

/**
 * The mark on the thing the person clicked to measure on: a thin cross centred on it, not words, and it never takes the pointer.
 * `at` is the point of the picture (0 to 1); `place` gives where that is drawn in the picture's box, in pixels, and is asked again
 * whenever the box changes size (a resize, a phone turned), so that the mark stays on the thing.
 */
export function PtzCalibrationMark({
  at,
  place,
}: {
  at: { x: number; y: number };
  place: (point: { x: number; y: number }) => { x: number; y: number };
}) {
  const mark = useRef<HTMLSpanElement>(null);
  const placeNow = useRef(place);
  useLayoutEffect(() => {
    placeNow.current = place;
  });
  useLayoutEffect(() => {
    const element = mark.current;
    if (!element) return undefined;
    const put = () => {
      const spot = placeNow.current(at);
      element.style.left = `${String(spot.x)}px`;
      element.style.top = `${String(spot.y)}px`;
    };
    put();
    const box = element.parentElement;
    if (!box || typeof ResizeObserver === 'undefined') return undefined;
    const observer = new ResizeObserver(put);
    observer.observe(box);
    return () => {
      observer.disconnect();
    };
  }, [at]);
  return (
    <span
      ref={mark}
      className={styles.ptzCalibrationMark}
      data-testid="ptz-calibration-mark"
      aria-hidden="true"
    />
  );
}
