import { Crosshair, Target } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Icon } from '../../components/Icon';
import styles from '../screens.module.css';
import { PtzPresetsMenu } from './PtzPresetsMenu';
import { CLICK_TO_MOVE_HINT } from './ptzText';
import type { PtzControl } from './usePtz';

/**
 * Click to move, Pick a target and Presets, in the stage's control row before the pause button (owner). Icons only: the row
 * has one line on a phone. The keyboard reaches them in this order: the time, Click to move, Pick a target, Presets, Pause, then the end
 * group. Shown only while the PTZ controls are; nothing where the camera cannot move. Pick a target (named so on 2026-11-16, as
 * "Follow" read as an autotrack switch) is there only for a camera that may follow (autotrack and detection on), off whenever the page
 * opens, and it and Click to move exclude each other: each is a mode of a click on the picture. Lucide `Target`: `Focus` is the
 * Following badge's, a follow under way.
 * On a camera the box turns by short timed turns (`offer.centerApproximate`, 2026-11-15), Click to move says it is approximate in its
 * name and its hint: the same button, never a second one or a mark on the picture.
 */
/** Whether the bar has anything to show for the camera: a pad-only camera has none, so nothing (no empty tray) is drawn for it. */
export function ptzBarHasControls(control: PtzControl): boolean {
  const { offer } = control;
  return offer !== null && (offer.center || control.followable || offer.presets);
}

export function PtzBarControls({ control }: { control: PtzControl }) {
  const { t } = useTranslation('core');
  const { offer, blocked } = control;
  if (offer === null) return null;
  const approximate = offer.centerApproximate === true;
  return (
    <>
      {offer.center && (
        <button
          type="button"
          className={styles.stageButton}
          aria-pressed={control.clickToMove}
          aria-label={approximate ? t('ptzSteps.clickToMoveApprox') : 'Click to move'}
          disabled={blocked}
          title={approximate ? t('ptzSteps.clickToMoveApproxHint') : CLICK_TO_MOVE_HINT}
          onClick={() => {
            control.setClickToMove(!control.clickToMove);
          }}
        >
          <Icon icon={Crosshair} />
        </button>
      )}
      {control.followable && (
        <button
          type="button"
          className={styles.stageButton}
          aria-pressed={control.followMode}
          aria-label={t('liveFollow.toggle')}
          disabled={blocked}
          title={t('liveFollow.toggleHint')}
          onClick={() => {
            control.setFollowMode(!control.followMode);
          }}
        >
          <Icon icon={Target} />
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
