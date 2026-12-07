import { useCallback, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../components/Button';
import { Popover } from '../../components/Popover';
import { StatusDot } from '../../components/StatusDot';
import { useNow } from '../useNow';
import { useDismiss } from '../useDismiss';
import stage from '../screens.module.css';
import { zonesPausedText } from './FollowStatus';
import styles from './ptz.module.css';

/*
 * A camera stuck away (its position unknown, its zones paused), said off the picture (the chip under the
 * camera's name covered the camera's own clock). On a wide bar a status beside the time opens the reason and "It's home,
 * resume zones"; on a phone held upright the PTZ button carries a warning dot and the opened PTZ controls say the line and
 * the action (`ZonesNotice`); a camera with nothing to move says it in More's sheet.
 */

/** A camera stuck away, as Live says it: when its zones resume by themselves, and the person's word that it is home. */
export interface StuckAway {
  /** When Bullseye resumes the zones by itself, on this browser's clock; null when nothing will ("Zones paused"). */
  resumeAt: number | null;
  /** "It's home, resume zones" is on its way: the button is busy. */
  busy: boolean;
  onHome: () => void;
}

/** The status's words now ("Zones resume in 1:23", "Resuming zones", "Zones paused") and its reason, ticking each second. */
export function useZonesWords(away: StuckAway): { text: string; hint: string } {
  const { t } = useTranslation('core');
  const now = useNow();
  const left = away.resumeAt === null ? null : away.resumeAt - now;
  return {
    text: zonesPausedText(left, t),
    hint: t(left === null ? 'liveFollow.zonesPausedHint' : 'liveFollow.zonesResumeHint'),
  };
}

/**
 * The wide bar's status, right after the time: a warning dot and the words, in tabular figures (the dot alone on a bar under
 * 880 px, the words its name and tooltip). A press opens the words, the reason and "It's home, resume zones" in a `Popover`
 * above it, busy on the button while it runs; it goes with the state.
 */
export function ZonesStatus({ away }: { away: StuckAway }) {
  const { t } = useTranslation('core');
  const { text, hint } = useZonesWords(away);
  const panelId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open, root, close);
  return (
    <span ref={root} className={stage.zoomControl}>
      <button
        ref={setTrigger}
        type="button"
        className={`${stage.stageButton} ${styles.zonesStatus}`}
        title={hint}
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        data-text=""
        data-testid="ptz-position-unknown"
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <StatusDot tone="warning" />
        <span className={styles.zonesStatusText}>{text}</span>
      </button>
      {open && (
        <Popover
          anchor={trigger}
          id={panelId}
          placement="top-start"
          role="dialog"
          aria-label={text}
          className={styles.zonesPanel}
          onTabOut={() => {
            close(true);
          }}
        >
          <p className={styles.zonesPanelTitle}>{text}</p>
          <p className={styles.zonesPanelHint}>{hint}</p>
          <Button
            variant="secondary"
            busy={away.busy}
            title={t('liveFollow.resumeZonesHint')}
            onClick={away.onHome}
          >
            {t('liveFollow.resumeZones')}
          </Button>
        </Popover>
      )}
    </span>
  );
}

/**
 * The line of the opened PTZ controls on a phone held upright: the dot, the words and "It's home, resume zones", in the PTZ
 * notice's look. Nothing while the camera is home.
 */
export function ZonesNotice({ away }: { away: StuckAway }) {
  const { t } = useTranslation('core');
  const { text, hint } = useZonesWords(away);
  return (
    <p className={`${styles.ptzNotice} ${styles.zonesNotice}`} data-testid="ptz-zones-notice">
      <StatusDot tone="warning" />
      <span className={styles.zonesStatusText} title={hint}>
        {text}
      </span>
      <Button
        variant="secondary"
        busy={away.busy}
        title={t('liveFollow.resumeZonesHint')}
        onClick={away.onHome}
      >
        {t('liveFollow.resumeZones')}
      </Button>
    </p>
  );
}

/** The away of a PTZ control while its position is unknown; undefined while it is known. */
export function stuckAwayOf(control: {
  positionUnknown: boolean;
  zonesResumeAt: number | null;
  confirmingHome: boolean;
  confirmHome: () => void;
}): StuckAway | undefined {
  return control.positionUnknown
    ? { resumeAt: control.zonesResumeAt, busy: control.confirmingHome, onHome: control.confirmHome }
    : undefined;
}
