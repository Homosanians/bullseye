/* eslint-disable jsx-a11y/no-noninteractive-element-interactions -- the button pad is an application region: pointer and keys are its job */
import { ChevronDown, ChevronLeft, ChevronRight, ChevronUp, Minus, Plus } from 'lucide-react';
import { useEffect, useId, useMemo, useRef, type KeyboardEvent, type PointerEvent } from 'react';
import { Icon } from '../../components/Icon';
import { ButtonPress, type ButtonDirection } from './ptzButtons';
import styles from './ptz.module.css';
import { CENTRE_HINT, PHONE_CENTRE_HINT } from './ptzText';
import type { PtzControl } from './usePtz';

/** The buttons, by the key that presses them from the pad and by what they do. */
const BUTTONS = [
  {
    id: 'up',
    label: 'Move up',
    keys: ['ArrowUp'],
    direction: { pan: 0, tilt: 1, zoom: 0 },
    icon: ChevronUp,
  },
  {
    id: 'left',
    label: 'Move left',
    keys: ['ArrowLeft'],
    direction: { pan: -1, tilt: 0, zoom: 0 },
    icon: ChevronLeft,
  },
  {
    id: 'right',
    label: 'Move right',
    keys: ['ArrowRight'],
    direction: { pan: 1, tilt: 0, zoom: 0 },
    icon: ChevronRight,
  },
  {
    id: 'down',
    label: 'Move down',
    keys: ['ArrowDown'],
    direction: { pan: 0, tilt: -1, zoom: 0 },
    icon: ChevronDown,
  },
  {
    id: 'in',
    label: 'Optical zoom in',
    keys: ['+', '='],
    direction: { pan: 0, tilt: 0, zoom: 1 },
    icon: Plus,
  },
  {
    id: 'out',
    label: 'Optical zoom out',
    keys: ['-', '_'],
    direction: { pan: 0, tilt: 0, zoom: -1 },
    icon: Minus,
  },
] as const satisfies readonly {
  id: string;
  label: string;
  keys: readonly string[];
  direction: ButtonDirection;
  icon: typeof Plus;
}[];

type ButtonId = (typeof BUTTONS)[number]['id'];

/**
 * The button pad (`ptz.pad` = buttons): up, down, left and right in a cross, and the lens pair beside it. A press moves the
 * camera at the button's speed from the moment it goes down until it is let go, and the release sends the Stop and nothing
 * else (a short press still moves for the shortest move). A camera that takes steps only is nudged instead, from the press and
 * again while it is held. The arrow keys and plus and minus do the same while the pad has the focus. Every way a press can
 * end ends it: the pointer lifted, lost or leaving, the window or the pad losing the focus, the pad turning off.
 */
export function ButtonPad({
  control,
  disabled,
  phone,
}: {
  control: PtzControl;
  disabled: boolean;
  phone: boolean;
}) {
  const helpId = useId();
  const { hold, nudge, caps } = control;
  const zoomShown = control.offer?.zoom === true || caps?.node?.relativeZoom === true;

  const presses = useMemo(() => {
    const made = {} as Record<ButtonId, ButtonPress>;
    for (const button of BUTTONS) {
      made[button.id] = new ButtonPress(
        {
          hold: (part, options) => {
            hold.update(part, options);
          },
          nudge: (direction) => {
            nudge(direction);
          },
        },
        button.direction,
      );
    }
    return made;
  }, [hold, nudge]);
  // The speed of the buttons and the kind of camera as they are now (a press already held keeps what it began with).
  const continuous = caps?.offer.move === true;
  useEffect(() => {
    for (const press of Object.values(presses)) press.configure(control.buttonSpeed, continuous);
  }, [presses, control.buttonSpeed, continuous]);
  // Other buttons (another camera): the presses of the old ones are over.
  useEffect(
    () => () => {
      for (const press of Object.values(presses)) press.cancel();
    },
    [presses],
  );
  /** The pointer that holds each button, so that a second finger does not let go of the first's. */
  const pointers = useRef(new Map<ButtonId, number>());
  /** The buttons whose pointer is captured: leaving them ends nothing. Without capture, leaving does. */
  const captured = useRef(new Set<ButtonId>());
  /** The keys that are down now, each with the button it pressed. */
  const keys = useRef(new Map<string, ButtonId>());

  const cancelAll = () => {
    pointers.current.clear();
    keys.current.clear();
    for (const press of Object.values(presses)) press.cancel();
  };
  const cancelRef = useRef(cancelAll);
  useEffect(() => {
    cancelRef.current = cancelAll;
  });

  // Every way out of a press that the buttons cannot see: the tab hides, the page goes, the window loses the focus, the pad is unmounted.
  useEffect(() => {
    const clear = () => {
      cancelRef.current();
    };
    const onHide = () => {
      if (document.visibilityState === 'hidden') clear();
    };
    document.addEventListener('visibilitychange', onHide);
    window.addEventListener('pagehide', clear);
    window.addEventListener('blur', clear);
    return () => {
      document.removeEventListener('visibilitychange', onHide);
      window.removeEventListener('pagehide', clear);
      window.removeEventListener('blur', clear);
      clear();
    };
  }, []);

  // A pad turned off (someone else has the camera) lets go of whatever it held.
  useEffect(() => {
    if (disabled) cancelRef.current();
  }, [disabled]);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (disabled || event.ctrlKey || event.metaKey || event.altKey) return;
    const button = BUTTONS.find((candidate) =>
      (candidate.keys as readonly string[]).includes(event.key),
    );
    if (!button) return;
    if (button.id === 'in' || button.id === 'out') {
      if (!zoomShown) return;
    }
    event.preventDefault();
    // The held move is resent on a timer; a key repeating changes nothing.
    if (event.repeat || keys.current.has(event.key)) return;
    keys.current.set(event.key, button.id);
    presses[button.id].press();
  };

  const onKeyUp = (event: KeyboardEvent<HTMLDivElement>) => {
    const id = keys.current.get(event.key);
    if (id === undefined) return;
    keys.current.delete(event.key);
    presses[id].release();
  };

  const buttonFor = (button: (typeof BUTTONS)[number]) => {
    const press = presses[button.id];
    return (
      <button
        key={button.id}
        type="button"
        className={styles.ptzDir}
        // Tab stops once, on the pad; the arrows and plus and minus do the work from there.
        tabIndex={-1}
        data-dir={button.id}
        disabled={disabled}
        aria-label={button.label}
        title={`${button.label}: hold to move, let go to stop`}
        onPointerDown={(event: PointerEvent<HTMLButtonElement>) => {
          if (event.pointerType === 'mouse' && event.button !== 0) return;
          event.preventDefault();
          if (pointers.current.has(button.id)) return;
          pointers.current.set(button.id, event.pointerId);
          captured.current.delete(button.id);
          try {
            event.currentTarget.setPointerCapture(event.pointerId);
            captured.current.add(button.id);
          } catch {
            // Without capture the pointer leaving the button ends the press (onPointerLeave below).
          }
          press.press();
        }}
        onPointerLeave={(event) => {
          if (captured.current.has(button.id)) return;
          if (pointers.current.get(button.id) !== event.pointerId) return;
          pointers.current.delete(button.id);
          press.cancel();
        }}
        onPointerUp={(event) => {
          if (pointers.current.get(button.id) !== event.pointerId) return;
          pointers.current.delete(button.id);
          press.release();
        }}
        onPointerCancel={(event) => {
          if (pointers.current.get(button.id) !== event.pointerId) return;
          pointers.current.delete(button.id);
          press.cancel();
        }}
        onLostPointerCapture={(event) => {
          if (pointers.current.get(button.id) !== event.pointerId) return;
          pointers.current.delete(button.id);
          press.cancel();
        }}
        onBlur={() => {
          if (pointers.current.has(button.id)) return;
          press.cancel();
        }}
        onKeyDown={(event) => {
          if (event.key !== ' ' && event.key !== 'Enter') return;
          event.preventDefault();
          event.stopPropagation();
          if (event.repeat || press.pressed) return;
          press.press();
        }}
        onKeyUp={(event) => {
          if (event.key !== ' ' && event.key !== 'Enter') return;
          event.preventDefault();
          event.stopPropagation();
          press.release();
        }}
        // A press by pointer or key is handled above; the click that follows asks for nothing more (and is not the picture's).
        onClick={(event) => {
          event.preventDefault();
          event.stopPropagation();
        }}
      >
        <Icon icon={button.icon} />
      </button>
    );
  };

  const [up, left, right, down, zoomIn, zoomOut] = BUTTONS;
  return (
    <div className={styles.ptzButtonBox}>
      <div
        className={styles.ptzButtonPad}
        role="group"
        aria-label="PTZ buttons"
        aria-describedby={helpId}
        aria-disabled={disabled || undefined}
        tabIndex={disabled ? -1 : 0}
        data-disabled={disabled ? '' : undefined}
        onKeyDown={onKeyDown}
        onKeyUp={onKeyUp}
        onBlur={(event) => {
          // Focus moving between the buttons and the pad is not leaving it.
          if (event.currentTarget.contains(event.relatedTarget)) return;
          keys.current.clear();
          if (pointers.current.size > 0) return;
          for (const press of Object.values(presses)) press.cancel();
        }}
      >
        <div className={styles.ptzCross}>
          {buttonFor(up)}
          {buttonFor(left)}
          <span className={styles.ptzCrossHub} aria-hidden="true" />
          {buttonFor(right)}
          {buttonFor(down)}
        </div>
        {zoomShown && (
          <div className={styles.ptzButtonLens} role="group" aria-label="Optical zoom">
            {buttonFor(zoomIn)}
            {buttonFor(zoomOut)}
          </div>
        )}
      </div>
      <p id={helpId} className="sr-only">
        Press and hold a button to move the camera; it moves until you let go. The arrow keys do the
        same while this is focused, and plus and minus zoom the lens.{' '}
        {control.caps?.home.supported === true ? 'H goes to the home position. ' : ''}Letting go
        stops it. {phone ? PHONE_CENTRE_HINT : CENTRE_HINT}
      </p>
    </div>
  );
}
