import { X } from 'lucide-react';
import { useContext, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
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
  /** The step the focus was placed for last: a new step moves it on. */
  const focused = useRef<string | null>(null);
  /** The button pressed last: it shows the wait, and stays on, so that it keeps the focus. */
  const [pressed, setPressed] = useState<string | null>(null);
  const press = (name: string, run: () => void) => ({
    waiting: pending && pressed === name,
    disabled: pending && pressed !== name,
    onClick: () => {
      setPressed(name);
      run();
    },
  });
  const key =
    phase.kind === 'choose' ||
    phase.kind === 'starting' ||
    phase.kind === 'done' ||
    phase.kind === 'failed'
      ? phase.kind
      : `${phase.kind}:${phase.axis}${phase.kind === 'mark' && phase.at !== null ? ':marked' : ''}`;
  // The focus goes to the first button of each step as it comes. Never to Cancel, which the next Enter would press:
  // a step with no other button that is on leaves the focus with the guide itself.
  useEffect(() => {
    const now = document.activeElement;
    const nowhere =
      now === null ||
      now === document.body ||
      now === root.current ||
      (now.matches(':disabled') && root.current?.contains(now) === true);
    if (focused.current === key && !nowhere) return;
    const button = body.current?.querySelector<HTMLButtonElement>(
      'button:not(:disabled, [data-cancel])',
    );
    focused.current = key;
    // Who went to Cancel stays there while steps with nothing else to press go by.
    if (!button && now?.matches('[data-cancel]')) return;
    (button ?? root.current)?.focus();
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
            data-cancel=""
            onClick={calibration.cancel}
          >
            <Icon icon={X} size="sm" />
          </button>
        )}
      </div>
      <div ref={body} className={styles.ptzPresets}>
        <p className={styles.ptzCalibrationStep} aria-live="polite">
          {stepText(phase, calibration.swapped, automatic)}
        </p>
        {axis !== null && <p className={styles.ptzHint}>{axis}</p>}
        <Status className={styles.ptzResult}>{calibration.message}</Status>
        {phase.kind === 'choose' && automatic && <MethodChoice calibration={calibration} />}
        <div className={styles.ptzPresetsActions}>
          {phase.kind === 'ready' && (
            <Button variant="primary" {...press('turn', calibration.turn)}>
              Turn the camera
            </Button>
          )}
          {phase.kind === 'mark' && (
            <Button
              variant="primary"
              {...press('turn', calibration.turn)}
              {...(phase.at === null && {
                disabled: true,
                title: NO_POINT,
                'aria-describedby': noPoint,
              })}
            >
              {calibration.turnWay === null
                ? 'Turn the camera'
                : `Turn the camera ${calibration.turnWay}`}
            </Button>
          )}
          {phase.kind === 'mark' && (
            <Button
              {...press('other', calibration.turnOther)}
              {...(phase.at === null
                ? { disabled: true, title: NO_POINT, 'aria-describedby': noPoint }
                : { 'aria-describedby': otherWayLine })}
            >
              Turn the other way
            </Button>
          )}
          {phase.kind === 'mark' && calibration.canRetry && (
            <Button {...press('retry', calibration.retry)}>Try automatic again</Button>
          )}
          {phase.kind === 'find' && (
            <Button
              {...press('less', calibration.turnLess)}
              {...(!calibration.canTurnLess && { disabled: true })}
            >
              I can’t find it
            </Button>
          )}
          {phase.kind === 'offer' && (
            <>
              <Button
                variant="primary"
                aria-describedby={refineLine}
                {...press('refine', calibration.refine)}
              >
                Refine automatically
              </Button>
              <Button {...press('skip', calibration.skip)}>Skip</Button>
            </>
          )}
          {phase.kind === 'failed' && phase.restart && (
            <Button variant="primary" {...press('restart', calibration.restart)}>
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
            <Button data-cancel="" onClick={calibration.cancel}>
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
