import type { JSX } from 'react';
import type { MetricsVerdict } from '../../api/types';
import { Button } from '../../components/Button';
import buttonStyles from '../../components/Button.module.css';
import { Card } from '../../components/Card';
import { cx } from '../../components/cx';
import { StatusDot, type StatusTone } from '../../components/StatusDot';
import { areaHref } from '../areas';
import styles from './system.module.css';

/** The Intelligence settings page: the Detection verdict's way to the detector's controls. */
export const INTELLIGENCE_HREF = `${areaHref('settings')}/intelligence`;

const TONE: Readonly<Record<MetricsVerdict['state'], StatusTone>> = {
  ok: 'success',
  warning: 'warning',
  problem: 'danger',
};

/** A verdict's state in words, read instead of its dot's colour. */
const STATE_WORD: Readonly<Record<MetricsVerdict['state'], string>> = {
  ok: 'ok',
  warning: 'warning',
  problem: 'problem',
};

export type VerdictName = 'Recording' | 'Detection';

function Verdict({
  name,
  verdict,
  onShowCameras,
}: {
  name: VerdictName;
  verdict: MetricsVerdict;
  onShowCameras: (name: VerdictName, cameraIds: readonly string[]) => void;
}): JSX.Element {
  const showCameras = verdict.cameraIds.length > 0;
  const intelligence = name === 'Detection';
  return (
    <Card
      title={name}
      status={<StatusDot tone={TONE[verdict.state]} label={STATE_WORD[verdict.state]} />}
    >
      <div className={styles.verdict}>
        <p className={styles.sentence}>{verdict.sentence}</p>
        {verdict.evidence && <p className={styles.evidence}>{verdict.evidence}</p>}
        {(showCameras || intelligence) && (
          <div className={styles.actions}>
            {showCameras && (
              <Button
                onClick={() => {
                  onShowCameras(name, verdict.cameraIds);
                }}
              >
                Show the cameras
              </Button>
            )}
            {intelligence && (
              <a
                href={INTELLIGENCE_HREF}
                className={cx(buttonStyles.button, buttonStyles.secondary)}
              >
                Intelligence settings
              </a>
            )}
          </div>
        )}
      </div>
    </Card>
  );
}

/** The two verdicts at the top of the page: what is wrong with recording and detection, and why. */
export function Verdicts({
  recording,
  detection,
  onShowCameras,
}: {
  recording: MetricsVerdict;
  detection: MetricsVerdict;
  onShowCameras: (name: VerdictName, cameraIds: readonly string[]) => void;
}): JSX.Element {
  return (
    <div className={styles.verdicts}>
      <Verdict name="Recording" verdict={recording} onShowCameras={onShowCameras} />
      <Verdict name="Detection" verdict={detection} onShowCameras={onShowCameras} />
    </div>
  );
}
