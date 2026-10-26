/* eslint-disable jsx-a11y/no-noninteractive-element-interactions -- the pad is an application region: pointer and keys are its job */
import { Crosshair, House, Minus, Plus, TriangleAlert } from 'lucide-react';
import { useEffect, useId, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { ButtonPad } from './PtzButtonPad';
import { PtzPresetsMenu } from './PtzPresetsMenu';
import { keyVelocity, knobOffset, padVelocity, zoomKeyVelocity, ZOOM_SPEED } from './ptzMath';
import styles from './ptz.module.css';
import { CENTRE_HINT, CLICK_TO_MOVE_HINT, PHONE_CENTRE_HINT, UNREACHABLE_LABEL } from './ptzText';
import type { PtzControl } from './usePtz';

/** On a phone the controls fade after this long without use, and come back with a tap. */
export const PHONE_HIDE_MS = 5000;
/** A stage lower than this is short: its overlay shrinks. */
export const SHORT_STAGE_PX = 360;

const ARROWS = new Set(['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight']);

/** The words of the Home button: its tooltip and its name. */
export const HOME_LABEL = 'Go to the home position';

/**
 * The joystick: a round pad. A drag from its centre moves the camera, faster the further out, and lets go with a
 * Stop. The arrow keys do the same while it has the focus (pressed is held, released is Stop), and `+` and `-`
 * zoom the lens. The pointer ends in every way a pointer can end.
 */
function Pad({
  control,
  disabled,
  phone,
}: {
  control: PtzControl;
  disabled: boolean;
  phone: boolean;
}) {
  const { hold } = control;
  const helpId = useId();
  const pad = useRef<HTMLDivElement>(null);
  const knob = useRef<HTMLSpanElement>(null);
  const pointer = useRef<number | null>(null);
  /** True while the pad holds the pointer capture: leaving the pad then ends nothing. */
  const captured = useRef(false);
  const keys = useRef(new Set<string>());
  const [moving, setMoving] = useState(false);

  const place = (x: number, y: number) => {
    if (knob.current) knob.current.style.transform = `translate(${String(x)}%, ${String(y)}%)`;
  };

  /** The thumb lifts (a let-go: a tap still makes the shortest move), or, with `now`, the drag ends otherwise (an exit: the Stop goes at once). */
  const letGo = (now = false) => {
    pointer.current = null;
    place(0, 0);
    setMoving(false);
    hold.update({ pan: 0, tilt: 0 }, { now });
  };

  const steer = (event: PointerEvent<HTMLDivElement>) => {
    const rect = pad.current?.getBoundingClientRect();
    if (!rect) return;
    const radius = rect.width / 2;
    const dx = event.clientX - (rect.left + radius);
    const dy = event.clientY - (rect.top + rect.height / 2);
    const velocity = padVelocity(dx, dy, radius);
    const at = knobOffset(velocity);
    // The knob follows the thumb up to the rim; its offset is a share of the pad's own size.
    place(at.x * 50, at.y * 50);
    hold.update({ pan: velocity.pan, tilt: velocity.tilt });
  };

  // The tab is hidden or the page goes: the hold is released (usePtz); the pad forgets its keys and its knob too,
  // so that the next key press starts a move again.
  useEffect(() => {
    const clear = () => {
      pointer.current = null;
      keys.current.clear();
      place(0, 0);
      setMoving(false);
    };
    const onHide = () => {
      if (document.visibilityState === 'hidden') clear();
    };
    document.addEventListener('visibilitychange', onHide);
    window.addEventListener('pagehide', clear);
    return () => {
      document.removeEventListener('visibilitychange', onHide);
      window.removeEventListener('pagehide', clear);
    };
  }, []);

  // A pad turned off (someone else has the camera) lets go of whatever it held.
  useEffect(() => {
    if (!disabled) return;
    pointer.current = null;
    keys.current.clear();
    place(0, 0);
  }, [disabled]);

  const steerKeys = () => {
    const velocity = keyVelocity(keys.current);
    const at = knobOffset(velocity);
    place(at.x * 50, at.y * 50);
    setMoving(velocity.pan !== 0 || velocity.tilt !== 0);
    hold.update({
      pan: velocity.pan,
      tilt: velocity.tilt,
      zoom: zoomKeyVelocity(keys.current),
    });
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (disabled || event.ctrlKey || event.metaKey || event.altKey) return;
    const key = event.key;
    const known = ARROWS.has(key) || ['+', '=', '-', '_'].includes(key);
    if (!known) return;
    event.preventDefault();
    // The server is sent the held move on a timer; a key repeating changes nothing.
    if (event.repeat || keys.current.has(key)) return;
    keys.current.add(key);
    steerKeys();
  };

  const onKeyUp = (event: KeyboardEvent<HTMLDivElement>) => {
    if (!keys.current.delete(event.key)) return;
    steerKeys();
  };

  return (
    <div className={styles.ptzPadBox}>
      <div
        ref={pad}
        className={styles.ptzPad}
        role="application"
        aria-label="PTZ pad"
        aria-roledescription="joystick"
        aria-describedby={helpId}
        aria-disabled={disabled || undefined}
        tabIndex={disabled ? -1 : 0}
        data-moving={moving && !disabled ? '' : undefined}
        data-disabled={disabled ? '' : undefined}
        onPointerDown={(event) => {
          if (disabled || pointer.current !== null) return;
          if (event.pointerType === 'mouse' && event.button !== 0) return;
          event.preventDefault();
          event.currentTarget.focus({ preventScroll: true });
          pointer.current = event.pointerId;
          captured.current = false;
          try {
            event.currentTarget.setPointerCapture(event.pointerId);
            captured.current = true;
          } catch {
            // The drag then ends when the pointer leaves, which is also a Stop.
          }
          setMoving(true);
          steer(event);
        }}
        onPointerMove={(event) => {
          if (pointer.current !== event.pointerId) return;
          steer(event);
        }}
        onPointerUp={(event) => {
          if (pointer.current === event.pointerId) letGo();
        }}
        onPointerCancel={(event) => {
          if (pointer.current === event.pointerId) letGo(true);
        }}
        onPointerLeave={(event) => {
          // Without capture the pad cannot follow the pointer out: the drag ends here, with a Stop.
          if (!captured.current && pointer.current === event.pointerId) letGo(true);
        }}
        onLostPointerCapture={(event) => {
          if (pointer.current === event.pointerId) letGo(true);
        }}
        onBlur={() => {
          keys.current.clear();
          letGo(true);
          hold.update({ zoom: 0 }, { now: true });
        }}
        onKeyDown={onKeyDown}
        onKeyUp={onKeyUp}
      >
        <span className={styles.ptzPadArrow} data-side="up" aria-hidden="true" />
        <span className={styles.ptzPadArrow} data-side="down" aria-hidden="true" />
        <span className={styles.ptzPadArrow} data-side="left" aria-hidden="true" />
        <span className={styles.ptzPadArrow} data-side="right" aria-hidden="true" />
        <span ref={knob} className={styles.ptzKnob} aria-hidden="true" />
      </div>
      <p id={helpId} className="sr-only">
        Hold the arrow keys to move the camera, plus and minus to zoom its lens.{' '}
        {control.caps?.home.supported === true ? 'H goes to the home position. ' : ''}Letting go
        stops it. {phone ? PHONE_CENTRE_HINT : CENTRE_HINT}
      </p>
    </div>
  );
}

/** One of the lens buttons: moves while pressed (pointer or Space and Enter), stops on every way out. */
function ZoomButton({
  control,
  direction,
  disabled,
}: {
  control: PtzControl;
  direction: 1 | -1;
  disabled: boolean;
}) {
  const { hold } = control;
  const pressed = useRef<number | null>(null);
  const byKey = useRef(false);
  const start = () => {
    hold.update({ zoom: direction * ZOOM_SPEED });
  };
  /** Let go (a tap still makes the shortest move), or, with `now`, an exit: the Stop goes at once. */
  const stop = (now = false) => {
    pressed.current = null;
    byKey.current = false;
    hold.update({ zoom: 0 }, { now });
  };
  const inward = direction === 1;
  return (
    <button
      type="button"
      className={styles.ptzLens}
      disabled={disabled}
      aria-label={inward ? 'Optical zoom in' : 'Optical zoom out'}
      title={
        inward
          ? 'Optical zoom in: the camera lens, while pressed. The magnifier in the control bar is the digital zoom.'
          : 'Optical zoom out: the camera lens, while pressed. The magnifier in the control bar is the digital zoom.'
      }
      onPointerDown={(event) => {
        if (event.pointerType === 'mouse' && event.button !== 0) return;
        event.preventDefault();
        pressed.current = event.pointerId;
        try {
          event.currentTarget.setPointerCapture(event.pointerId);
        } catch {
          // Pointer leave then ends it.
        }
        start();
      }}
      onPointerUp={(event) => {
        if (pressed.current === event.pointerId) stop();
      }}
      onPointerCancel={(event) => {
        if (pressed.current === event.pointerId) stop(true);
      }}
      onLostPointerCapture={(event) => {
        if (pressed.current === event.pointerId) stop(true);
      }}
      onBlur={() => {
        stop(true);
      }}
      onKeyDown={(event) => {
        if (event.key !== ' ' && event.key !== 'Enter') return;
        event.preventDefault();
        if (event.repeat || byKey.current) return;
        byKey.current = true;
        start();
      }}
      onKeyUp={(event) => {
        if (event.key !== ' ' && event.key !== 'Enter') return;
        event.preventDefault();
        if (byKey.current) stop();
      }}
      // A press by pointer or keyboard is handled above; the click that follows asks for nothing more.
      onClick={(event) => {
        event.preventDefault();
      }}
    >
      <Icon icon={inward ? Plus : Minus} />
    </button>
  );
}

/**
 * The Home button: a round button like the zoom pair's, beside it. Its click and double-click end here: they are not
 * the picture's (a double-click there centres the camera).
 */
function HomeButton({ control, disabled }: { control: PtzControl; disabled: boolean }) {
  const button = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    const element = button.current;
    if (!element) return;
    // Native, because the picture listens natively on an element above this one. (A native stop of the click would keep React from it.)
    const stop = (event: Event) => {
      event.stopPropagation();
    };
    element.addEventListener('dblclick', stop);
    return () => {
      element.removeEventListener('dblclick', stop);
    };
  }, []);
  return (
    <div className={styles.ptzLensPair}>
      <button
        ref={button}
        type="button"
        className={styles.ptzLens}
        disabled={disabled}
        aria-label={HOME_LABEL}
        title={HOME_LABEL}
        onClick={(event) => {
          event.stopPropagation();
          control.goHome();
        }}
      >
        <Icon icon={House} />
      </button>
    </div>
  );
}

export interface PtzOverlayProps {
  control: PtzControl;
  /** The presets panel is open (desktop: docked beside the picture; phone: a sheet). */
  panelOpen: boolean;
  onTogglePanel: () => void;
  /** Shows the presets window if it is not shown (the menu's "All presets…"). */
  onOpenPanel: () => void;
}

/**
 * The PTZ controls over the lower left of the picture: the pad, the optical zoom pair and the presets button, and
 * one line that says why they are off, or what a command came to. On a phone it fades after a few seconds without
 * use; the small PTZ button that is left brings it back.
 */
export function PtzOverlay({ control, panelOpen, onTogglePanel, onOpenPanel }: PtzOverlayProps) {
  const { offer, blocked, notice, unreachable } = control;
  const phone = useMediaQuery(PHONE_QUERY);
  const [awake, setAwake] = useState(true);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const root = useRef<HTMLDivElement>(null);
  /** Click to move as it is now, for the fade's timer. */
  const clickToMoveRef = useRef(control.clickToMove);
  useEffect(() => {
    clickToMoveRef.current = control.clickToMove;
  }, [control.clickToMove]);
  /** The picture is short (a phone, a stage that is mostly bar): a smaller pad. */
  const [short, setShort] = useState(false);
  useEffect(() => {
    const stage = root.current?.parentElement;
    if (!stage || typeof ResizeObserver === 'undefined') return;
    const look = () => {
      setShort(stage.clientHeight < SHORT_STAGE_PX);
    };
    look();
    const watch = new ResizeObserver(look);
    watch.observe(stage);
    return () => {
      watch.disconnect();
    };
  }, [offer]);

  // The presets window stands above the controls: it takes their real height, whatever the pad, the notice and the text size are.
  useEffect(() => {
    const element = root.current;
    const stage = element?.parentElement;
    if (!element || !stage || typeof ResizeObserver === 'undefined') return;
    const measure = () => {
      stage.style.setProperty('--ptz-overlay-height', `${String(element.offsetHeight)}px`);
    };
    measure();
    const watch = new ResizeObserver(measure);
    watch.observe(element);
    return () => {
      watch.disconnect();
      stage.style.removeProperty('--ptz-overlay-height');
    };
  }, [offer, phone, awake]);

  const wake = () => {
    setAwake(true);
    if (timer.current !== null) clearTimeout(timer.current);
    timer.current = null;
    if (!phone) return;
    timer.current = setTimeout(() => {
      timer.current = null;
      // Never while a move is held, nor while Click to move is on: a tap on the picture then moves the camera, and the
      // controls that say so stay in sight.
      if (control.hold.active || clickToMoveRef.current) wake();
      else setAwake(false);
    }, PHONE_HIDE_MS);
  };
  const wakeRef = useRef(wake);
  useEffect(() => {
    wakeRef.current = wake;
  });
  useEffect(() => {
    wakeRef.current();
    return () => {
      if (timer.current !== null) clearTimeout(timer.current);
    };
  }, [phone]);

  if (offer === null) return null;
  const onHomeKey = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key !== 'h' && event.key !== 'H') return;
    if (blocked || control.caps?.home.supported !== true) return;
    if (event.ctrlKey || event.metaKey || event.altKey) return;
    event.preventDefault();
    // A key held down goes once.
    if (!event.repeat) control.goHome();
  };
  const hidden = phone && !awake;

  if (hidden) {
    return (
      <div
        ref={root}
        className={styles.ptzOverlay}
        data-hidden=""
        data-short={short ? '' : undefined}
      >
        <button
          type="button"
          className={styles.ptzWake}
          aria-label="Wake the PTZ controls"
          onClick={wake}
        >
          PTZ
        </button>
      </div>
    );
  }

  return (
    // The overlay only watches for use, to keep itself on screen.
    <div
      ref={root}
      className={styles.ptzOverlay}
      data-short={short ? '' : undefined}
      data-testid="ptz-overlay"
      onPointerDownCapture={wake}
      onKeyDownCapture={wake}
    >
      <Status
        className={blocked ? `${styles.ptzNotice} ${styles.ptzNoticeBusy}` : styles.ptzNotice}
      >
        {notice}
      </Status>
      {/* H goes home from anywhere in the controls (the pad, the lens buttons, Home itself). */}
      {/* eslint-disable-next-line jsx-a11y/no-static-element-interactions -- a key handler on the group of controls that each take keys themselves */}
      <div className={styles.ptzControls} onKeyDown={onHomeKey}>
        {control.pad === 'buttons' ? (
          <ButtonPad control={control} disabled={blocked} phone={phone} />
        ) : (
          <Pad control={control} disabled={blocked} phone={phone} />
        )}
        {unreachable && (
          // Said by the icon alone: no line of text on the picture, nothing that shakes or flashes.
          <span
            className={styles.ptzUnreachable}
            role="img"
            aria-label={UNREACHABLE_LABEL}
            title={UNREACHABLE_LABEL}
          >
            <Icon icon={TriangleAlert} />
          </span>
        )}
        {offer.zoom && control.pad !== 'buttons' && (
          <div className={styles.ptzLensPair} role="group" aria-label="Optical zoom">
            <ZoomButton control={control} direction={1} disabled={blocked} />
            <span className={styles.ptzLensLabel}>Optical zoom</span>
            <ZoomButton control={control} direction={-1} disabled={blocked} />
          </div>
        )}
        {control.caps?.home.supported === true && (
          <HomeButton control={control} disabled={blocked} />
        )}
        {offer.center && (
          <button
            type="button"
            className={styles.ptzPresetsButton}
            aria-pressed={control.clickToMove}
            aria-label="Click to move"
            disabled={blocked}
            title={CLICK_TO_MOVE_HINT}
            onClick={() => {
              control.setClickToMove(!control.clickToMove);
            }}
          >
            <Icon icon={Crosshair} />
            {/* A phone has no room for the words beside the pad: the icon, its name and its tooltip say it. */}
            {!phone && <span>Click to move</span>}
          </button>
        )}
        {offer.presets && (
          <PtzPresetsMenu
            control={control}
            panelOpen={panelOpen}
            onTogglePanel={onTogglePanel}
            onOpenPanel={onOpenPanel}
          />
        )}
      </div>
    </div>
  );
}
