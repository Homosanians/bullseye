import { X } from 'lucide-react';
import { useEffect, useId, useRef } from 'react';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import styles from './ptz.module.css';
import type { PtzCalibration } from './usePtzCalibration';

const percent = (share: number) => `${String(Math.round(share * 100))}%`;

/** The words of a step, short and plain: what to look at, then where to click. */
function stepText(phase: PtzCalibration['phase']): string {
  switch (phase.kind) {
    case 'starting':
      return 'Getting the camera ready…';
    case 'note':
      return 'Note what is under the cross in the middle of the picture.';
    case 'find':
      return 'Click where that thing is now.';
    case 'done':
      return `The picture spans ${percent(phase.pan)} of the pan range and ${percent(phase.tilt)} of the tilt range.`;
    case 'failed':
      return 'The calibration could not go on.';
  }
}

/** Which of the two turns this is, under the step. */
function axisText(phase: PtzCalibration['phase']): string | null {
  if (phase.kind !== 'note' && phase.kind !== 'find') return null;
  return phase.axis === 'pan' ? '1 of 2: left and right' : '2 of 2: up and down';
}

/**
 * The guide of the click-to-move calibration, docked along the left edge of the picture where the presets window is (never text
 * over the picture: the cross in its middle is the only mark there). The box's words for a failure are its message line.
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
    phase.kind === 'note' || phase.kind === 'find' ? `${phase.kind}:${phase.axis}` : phase.kind;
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
          {phase.kind === 'note' && (
            <Button variant="primary" disabled={pending} onClick={calibration.turn}>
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

/** The thin cross at the middle of the picture while the calibration runs: a mark, not words, and it never takes the pointer. */
export function PtzCalibrationCross() {
  return (
    <span
      className={styles.ptzCalibrationCross}
      data-testid="ptz-calibration-cross"
      aria-hidden="true"
    />
  );
}
