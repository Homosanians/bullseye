import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FaceCalibration } from '../../api/types';
import { formatPercent } from '../../screens/format';

/**
 * The match threshold's note on the faces tab (1h Task 9; PR 461 review): "Not
 * calibrated yet" until an administrator accepts a calibrated threshold, and which rule the
 * calibration says: a raise it suggests, or how many more confirmed matches a lowering needs.
 * Never a promise of "under 1 in 100" that the bound does not hold. Nothing while it is read, or
 * for someone who may not read the calibration.
 */
export function useCalibrationNote(): ReactNode {
  const { t } = useTranslation('core');
  const api = useApi();
  const [calibration, setCalibration] = useState<FaceCalibration | null>(null);
  useEffect(() => {
    let live = true;
    api.getFaceCalibration().then(
      (read) => {
        if (live) setCalibration(read);
      },
      () => {
        if (live) setCalibration(null);
      },
    );
    return () => {
      live = false;
    };
  }, [api]);
  if (calibration === null) return null;
  const lines: string[] = [];
  if (!calibration.calibrated) lines.push(t('faces.notCalibrated'));
  if (calibration.rule === 'raise' && calibration.proposed !== null) {
    lines.push(t('faces.calibrationRaise', { percent: formatPercent(calibration.proposed) }));
  } else if (calibration.rule === null && calibration.lowerNeeds !== null) {
    lines.push(t('faces.calibrationLowerNeeds', { count: calibration.lowerNeeds }));
  }
  if (lines.length === 0) return null;
  return lines.map((line) => <span key={line}>{line}</span>);
}
