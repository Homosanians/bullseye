import { X } from 'lucide-react';
import { useContext, useEffect, useId, useLayoutEffect, useRef } from 'react';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import styles from './ptz.module.css';
import {
  CalibrationMethodsContext,
  movesAcross,
  wayOf,
  type PtzCalibration,
} from './usePtzCalibration';

const percent = (share: number) => `${String(Math.round(share * 100))}%`;

/** Why the turns by hand wait, while nothing is marked. */
const NO_POINT = 'Click a point in the picture first';

/** The words of a step, short and plain: what happens, or where to click. */
function stepText(phase: PtzCalibration['phase'], swapped: boolean, automatic: boolean): string {
  switch (phase.kind) {
    case 'choose':
      // Manual only: the guide goes on to By hand at once, so this shows for a moment at most.
      return automatic ? 'How should the turns be measured?' : 'Getting the camera ready…';
    case 'starting':
      return 'Getting the camera ready…';
    case 'ready':
      return 'Bullseye turns the camera and measures the turn from the video.';
    case 'measuring':
      if (phase.stage === 1) return 'Measuring the turn from the video…';
      return phase.direction === undefined
        ? 'Fine measurement…'
        : `Fine measurement, turning ${wayOf(phase.direction, phase.axis, swapped)}…`;
    case 'returning':
      return 'Turning the camera back…';
    case 'mark':
      return phase.at === null
        ? 'Click something easy to recognise in the picture.'
        : 'Turn the camera, or click something else.';
    case 'find':
      return 'Click the same thing again.';
    case 'offer':
      return `Your clicks measured ${percent(phase.share)}. Refine it?`;
    case 'done':
      return `The picture spans ${percent(phase.pan)} of the pan range and ${percent(phase.tilt)} of the tilt range.`;
    case 'failed':
      return 'The calibration could not go on.';
  }
}

/** Which of the two turns this is, under the step. */
function axisText(phase: PtzCalibration['phase'], swapped: boolean): string | null {
  if (
    phase.kind === 'choose' ||
    phase.kind === 'starting' ||
    phase.kind === 'done' ||
    phase.kind === 'failed'
  ) {
    return null;
  }
  const order = phase.axis === 'pan' ? '1 of 2' : '2 of 2';
  return `${order}: ${movesAcross(phase.axis, swapped) ? 'left and right' : 'up and down'}`;
}

/** The two methods offered when the guide opens, each with its one line. */
function MethodChoice({ calibration }: { calibration: PtzCalibration }) {
  const autoLine = useId();
  const handLine = useId();
  return (
    <div className={styles.ptzCalibrationChoices}>
      <div className={styles.ptzCalibrationChoice}>
        <Button
          variant="primary"
          aria-describedby={autoLine}
          disabled={calibration.pending}
          onClick={() => {
            calibration.choose('auto');
          }}
        >
          Automatic
        </Button>
        <p id={autoLine} className={styles.ptzHint}>
          Bullseye turns the camera and measures the turn from the video.
        </p>
      </div>
      <div className={styles.ptzCalibrationChoice}>
        <Button
          aria-describedby={handLine}
          disabled={calibration.pending}
          onClick={() => {
            calibration.choose('hand');
          }}
        >
          By hand
        </Button>
        <p id={handLine} className={styles.ptzHint}>
          Click any point, then click it again after each turn.
        </p>
      </div>
    </div>
  );
}

/**
 * The guide of the click-to-move calibration, docked along the left edge of the picture where the presets window is (never text
 * over the picture: the mark of the thing the person clicked is the only one there). What a step came to, or the box's words for
 * a failure, is its message line.
 */
export function PtzCalibrationPanel({ calibration }: { calibration: PtzCalibration }) {
  const heading = useId();
  const noPoint = useId();
  const otherWayLine = useId();
  const refineLine = useId();
  const { phase, pending } = calibration;
  const { automatic } = useContext(CalibrationMethodsContext);
  const axis = axisText(phase, calibration.swapped);
  const root = useRef<HTMLElement>(null);
  /** The step's body: its choices and its buttons. */
  const body = useRef<HTMLDivElement>(null);
  /** The step whose button had the focus last: a new step moves it on. */
  const focused = useRef<string | null>(null);
  /** The button of the step that had the focus last: a refused request gives it back to the one that was pressed. */
  const pressed = useRef<HTMLButtonElement | null>(null);
  const key =
    phase.kind === 'choose' ||
    phase.kind === 'starting' ||
    phase.kind === 'done' ||
    phase.kind === 'failed'
      ? phase.kind
      : `${phase.kind}:${phase.axis}${phase.kind === 'mark' && phase.at !== null ? ':marked' : ''}`;
  // The focus goes to the button of each step as it comes. While a request is on its way the buttons are off and the guide
  // itself holds it, never Cancel, which the next Enter would press; then it goes back to the button.
  useEffect(() => {
    const now = document.activeElement;
    const nowhere = now === null || now === document.body;
    const held = now === root.current;
    if (pending) {
      const off = now instanceof HTMLButtonElement && now.disabled && root.current?.contains(now);
      if (nowhere || off === true) root.current?.focus();
      return;
    }
    if (focused.current === key && !nowhere && !held) return;
    const same = focused.current === key && body.current?.contains(pressed.current) === true;
    const button =
      same && pressed.current?.disabled === false
        ? pressed.current
        : body.current?.querySelector<HTMLButtonElement>('button:not(:disabled)');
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
      className={styles.ptzPanel}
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
      <div
        ref={body}
        className={styles.ptzPresets}
        onFocus={({ target }) => {
          if (target instanceof HTMLButtonElement) pressed.current = target;
        }}
      >
        <p className={styles.ptzCalibrationStep} aria-live="polite">
          {stepText(phase, calibration.swapped, automatic)}
        </p>
        {axis !== null && <p className={styles.ptzHint}>{axis}</p>}
        <Status className={styles.ptzResult}>{calibration.message}</Status>
        {phase.kind === 'choose' && automatic && <MethodChoice calibration={calibration} />}
        <div className={styles.ptzPresetsActions}>
          {phase.kind === 'ready' && (
            // eslint-disable-next-line bullseye/saving-fields -- The way is chosen before anything is sent.
            <Button variant="primary" disabled={pending} onClick={calibration.turn}>
              Turn the camera
            </Button>
          )}
          {phase.kind === 'mark' && (
            <Button
              variant="primary"
              disabled={pending || phase.at === null}
              title={phase.at === null ? NO_POINT : undefined}
              aria-describedby={phase.at === null ? noPoint : undefined}
              onClick={calibration.turn}
            >
              {calibration.turnWay === null
                ? 'Turn the camera'
                : `Turn the camera ${calibration.turnWay}`}
            </Button>
          )}
          {phase.kind === 'mark' && (
            <Button
              disabled={pending || phase.at === null}
              title={phase.at === null ? NO_POINT : undefined}
              aria-describedby={phase.at === null ? noPoint : otherWayLine}
              onClick={calibration.turnOther}
            >
              Turn the other way
            </Button>
          )}
          {phase.kind === 'mark' && calibration.canRetry && (
            <Button disabled={pending} onClick={calibration.retry}>
              Try automatic again
            </Button>
          )}
          {phase.kind === 'find' && (
            <Button disabled={pending || !calibration.canTurnLess} onClick={calibration.turnLess}>
              I can’t find it
            </Button>
          )}
          {phase.kind === 'offer' && (
            <>
              <Button
                variant="primary"
                disabled={pending}
                aria-describedby={refineLine}
                onClick={calibration.refine}
              >
                Refine automatically
              </Button>
              <Button disabled={pending} onClick={calibration.skip}>
                Skip
              </Button>
            </>
          )}
          {phase.kind === 'failed' && phase.restart && (
            <Button variant="primary" disabled={pending} onClick={calibration.restart}>
              Start again
            </Button>
          )}
          {phase.kind === 'done' ? (
            <>
              <Button variant="primary" onClick={calibration.finish}>
                Done
              </Button>
              <Button onClick={calibration.again}>Calibrate again</Button>
            </>
          ) : (
            <Button onClick={calibration.cancel}>
              {phase.kind === 'failed' ? 'Close' : 'Cancel'}
            </Button>
          )}
        </div>
        {phase.kind === 'mark' && phase.at === null && (
          <span id={noPoint} hidden>
            {NO_POINT}
          </span>
        )}
        {phase.kind === 'mark' && phase.at !== null && (
          <p id={otherWayLine} className={styles.ptzHint}>
            The other way, the point may leave the picture.
          </p>
        )}
        {phase.kind === 'offer' && (
          <p id={refineLine} className={styles.ptzHint}>
            A bigger turn, measured by Bullseye from the video.
          </p>
        )}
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
