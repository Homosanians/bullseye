import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { describeError } from '../../screens/errors';
import type { FaceCalibration } from '../../api/types';
import { Button } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { formatPercent } from '../../screens/format';
import type { SettingsScope } from '../../screens/settings/useSettingsScope';
import { formatDate } from '../../time/boxTime';

/**
 * The match threshold's note on the faces tab (1h Tasks 9 and 14; PR 461
 * review): "Not calibrated yet" until an administrator accepts a calibrated threshold, then the day
 * the threshold in force was accepted; and which rule the calibration says: a raise or a lowering
 * it suggests, with Accept, or how many more confirmed matches a lowering needs. Never a promise of
 * "under 1 in 100" that the bound does not hold. Nothing while it is read, or for someone who may
 * not read the calibration.
 *
 * Accept writes the global threshold at once, outside the Save bar, and is audited: the scope reads
 * the settings again so the next Save goes on from the new revision. While the threshold has an
 * unsaved edit Accept waits, so the edit never silently overwrites the accepted value.
 */
export function useCalibrationNote(scope: SettingsScope, path: string): ReactNode {
  const { t } = useTranslation('core');
  const api = useApi();
  const [calibration, setCalibration] = useState<FaceCalibration | null>(null);
  const [accepting, setAccepting] = useState(false);
  const failures = useSaveFailures();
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
  else if (calibration.calibratedAt !== null) {
    lines.push(t('faces.calibratedOn', { date: formatDate(calibration.calibratedAt) }));
  }
  const proposed =
    calibration.rule !== null && calibration.proposed !== null ? calibration.proposed : null;
  if (proposed !== null) {
    const percent = formatPercent(proposed);
    lines.push(
      t(calibration.rule === 'raise' ? 'faces.calibrationRaise' : 'faces.calibrationLower', {
        percent,
      }),
    );
  } else if (calibration.rule === null && calibration.lowerNeeds !== null) {
    lines.push(t('faces.calibrationLowerNeeds', { count: calibration.lowerNeeds }));
  }
  if (lines.length === 0) return null;
  const accept = () => {
    setAccepting(true);
    api.acceptFaceCalibration().then(
      (answer) => {
        setAccepting(false);
        failures.succeed('accept');
        setCalibration(answer);
        // A leftover edit equal to the old value would show it, and a Save would put it back.
        if (scope.draft[path] !== undefined) scope.discard([path]);
        scope.refresh();
      },
      (error: unknown) => {
        setAccepting(false);
        failures.fail('accept', t('faces.calibrationThreshold'), describeError(error).title);
        // The proposal may have changed meanwhile (more reviews, a threshold saved elsewhere).
        api.getFaceCalibration().then(setCalibration, () => undefined);
      },
    );
  };
  return (
    <>
      {lines.map((line) => (
        <span key={line}>{line}</span>
      ))}
      {proposed !== null && (
        <Button
          variant="text"
          waiting={accepting}
          disabled={scope.changed([path]).length > 0}
          saveFailure={failures.of('accept')}
          onClick={accept}
        >
          {t('faces.calibrationAccept', { percent: formatPercent(proposed) })}
        </Button>
      )}
      {failures.announcer}
    </>
  );
}
