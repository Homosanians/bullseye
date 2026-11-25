import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';

/**
 * The match threshold's note on the faces tab (1h Task 9): "Not calibrated yet"
 * until an administrator accepts a calibrated threshold. Nothing while it is read, once calibrated,
 * or for someone who may not read the calibration.
 */
export function useCalibrationNote(): string | null {
  const { t } = useTranslation('core');
  const api = useApi();
  const [calibrated, setCalibrated] = useState<boolean | null>(null);
  useEffect(() => {
    let live = true;
    api.getFaceCalibration().then(
      (calibration) => {
        if (live) setCalibrated(calibration.calibrated);
      },
      () => {
        if (live) setCalibrated(null);
      },
    );
    return () => {
      live = false;
    };
  }, [api]);
  return calibrated === false ? t('faces.notCalibrated') : null;
}
