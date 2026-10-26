import { useLayoutEffect, useRef, useState } from 'react';
import { BottomSheet } from '../../components/BottomSheet';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { PtzOverlay } from './PtzOverlay';
import { PtzPanel, PtzPresets } from './PtzPanel';
import styles from './ptz.module.css';
import type { PtzControl } from './usePtz';

/** The ring of a click to move, where the picture was clicked (screen coordinates, placed against the stage it is drawn on). */
function PtzTarget({ target }: { target: PtzControl['target'] }) {
  const ring = useRef<HTMLSpanElement>(null);
  useLayoutEffect(() => {
    const element = ring.current;
    if (!element || target === null) return;
    const stage = (element.offsetParent ?? element.parentElement)?.getBoundingClientRect();
    element.style.left = `${String(target.x - (stage?.left ?? 0))}px`;
    element.style.top = `${String(target.y - (stage?.top ?? 0))}px`;
  }, [target]);
  if (target === null) return null;
  return (
    <span
      key={target.id}
      ref={ring}
      className={styles.ptzTarget}
      data-testid="ptz-target"
      aria-hidden="true"
    />
  );
}

const OPEN_KEY = 'bullseye.ptzPresetsOpen';

/** Whether this browser left the presets window open: null when it never said (or storage is not there). */
function readOpen(): boolean | null {
  try {
    const stored = window.localStorage.getItem(OPEN_KEY);
    return stored === null ? null : stored === '1';
  } catch {
    return null;
  }
}

function writeOpen(open: boolean): void {
  try {
    window.localStorage.setItem(OPEN_KEY, open ? '1' : '0');
  } catch {
    // Not kept; it is open or shut for this visit.
  }
}

/**
 * What the one-camera view adds for a camera that moves, while PTZ is shown: the pad and lens buttons over the
 * picture, and the presets, docked along the left edge of the picture on a desktop and in a sheet on a phone. Nothing at all
 * where the camera cannot move, the user may not move it, or the view is Playback.
 */
export function PtzLayer({ control }: { control: PtzControl }) {
  const phone = useMediaQuery(PHONE_QUERY);
  // A desktop shows the presets with the controls unless this browser left them shut; a phone keeps them behind their button.
  const [panelOpen, setPanelOpen] = useState(() => !phone && (readOpen() ?? true));
  const setOpen = (open: boolean) => {
    setPanelOpen(open);
    if (!phone) writeOpen(open);
  };
  const { offer, shown } = control;
  if (offer === null || !shown) return null;

  const close = () => {
    setOpen(false);
  };
  return (
    <>
      <PtzTarget target={control.target} />
      <PtzOverlay
        control={control}
        panelOpen={panelOpen}
        onTogglePanel={() => {
          setOpen(!panelOpen);
        }}
        onOpenPanel={() => {
          setOpen(true);
        }}
      />
      {panelOpen &&
        offer.presets &&
        (phone ? (
          <BottomSheet title="Presets" onClose={close}>
            <div className={styles.ptzSheetBody}>
              <PtzPresets control={control} />
            </div>
          </BottomSheet>
        ) : (
          <PtzPanel control={control} onClose={close} />
        ))}
    </>
  );
}
