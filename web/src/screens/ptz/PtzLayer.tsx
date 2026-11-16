import { useLayoutEffect, useRef } from 'react';
import { usePermissions } from '../../api/permissions';
import { BottomSheet } from '../../components/BottomSheet';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { FollowStatus, useCameraFollowRule } from './FollowStatus';
import { PtzOverlay } from './PtzOverlay';
import { PtzPanel, PtzPresets } from './PtzPanel';
import styles from './ptz.module.css';
import type { FollowControl } from './useFollow';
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

/**
 * What the one-camera view adds for a camera that moves, while PTZ is shown: the pad and lens buttons over the
 * picture, and the presets window, docked along the left edge of the picture on a desktop and in a sheet on a phone. Nothing at all
 * where the camera cannot move, the user may not move it, or the view is Playback. On a camera that may follow, the overlay
 * carries the auto-follow status (`FollowStatus`): the camera's Follow automatically, read once for an admin.
 */
export function PtzLayer({ control, follow }: { control: PtzControl; follow?: FollowControl }) {
  const phone = useMediaQuery(PHONE_QUERY);
  const { isAdmin } = usePermissions();
  const { offer, shown, panelOpen, setPanelOpen: setOpen } = control;
  const followable = follow !== undefined && control.followable;
  const rule = useCameraFollowRule(control.deviceId, followable && isAdmin);
  if (offer === null || !shown) return null;

  const close = () => {
    setOpen(false);
  };
  return (
    <>
      <PtzTarget target={control.target} />
      <PtzOverlay
        control={control}
        status={
          followable && <FollowStatus deviceId={control.deviceId} follow={follow} rule={rule} />
        }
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
