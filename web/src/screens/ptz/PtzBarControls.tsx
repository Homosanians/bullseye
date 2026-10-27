import { Crosshair } from 'lucide-react';
import { Icon } from '../../components/Icon';
import styles from '../screens.module.css';
import { PtzPresetsMenu } from './PtzPresetsMenu';
import { CLICK_TO_MOVE_HINT } from './ptzText';
import type { PtzControl } from './usePtz';

/**
 * Click to move and Presets, in the stage's control row before the pause button (owner, PTZ round 3). Icons only: the row has one
 * line on a phone. The keyboard reaches them in this order: the time, Click to move, Presets, Pause, then the end group.
 * Shown only while the PTZ controls are; nothing where the camera cannot move.
 */
export function PtzBarControls({ control }: { control: PtzControl }) {
  const { offer, blocked } = control;
  if (offer === null) return null;
  return (
    <>
      {offer.center && (
        <button
          type="button"
          className={styles.stageButton}
          aria-pressed={control.clickToMove}
          aria-label="Click to move"
          disabled={blocked}
          title={CLICK_TO_MOVE_HINT}
          onClick={() => {
            control.setClickToMove(!control.clickToMove);
          }}
        >
          <Icon icon={Crosshair} />
        </button>
      )}
      {offer.presets && (
        <PtzPresetsMenu
          control={control}
          panelOpen={control.panelOpen}
          onTogglePanel={() => {
            control.setPanelOpen(!control.panelOpen);
          }}
          onOpenPanel={() => {
            control.setPanelOpen(true);
          }}
        />
      )}
    </>
  );
}
