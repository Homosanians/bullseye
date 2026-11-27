import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FaceCalibration } from '../../api/types';
import { Button } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { describeError } from '../../screens/errors';
import { formatPercent } from '../../screens/format';
import type { SettingsScope } from '../../screens/settings/useSettingsScope';
import { formatDate } from '../../time/boxTime';
import type { GlobalNote } from '../fieldSpecs';

/** Two thresholds are the same value: stored values are hundredths, read back as floats. */
const sameThreshold = (a: number, b: number) => Math.abs(a - b) < 1e-6;

/**
 * The match threshold's note on the faces tab (1h Tasks 9 and 14; PR 461 and
 * 477 reviews): "Not calibrated yet" until an administrator accepts a calibrated threshold; then
 * "Calibrated on" and the day while the threshold in force is the value accepted, or "Set by hand"
 * once it was changed since; and which rule the calibration says: a raise or a lowering it
 * suggests, with Accept, or how many more confirmed matches a lowering needs. Never a promise of
 * "under 1 in 100" that the bound does not hold. Nothing while it is read, or for someone who may
 * not read the calibration. It is read again after every save of the layer, so a threshold saved
 * at the proposed value takes its Accept away.
 *
 * Accept is the note's action, never read out with the field. It names the value it shows, so a
 * proposal that moved meanwhile is refused (409) rather than written under another value; it
 * writes the global threshold at once, outside the Save bar, and is audited. Then the scope reads
 * the settings again so the next Save goes on from the new revision. It waits, saying why, while the
 * threshold has an unsaved edit (which it would overwrite) or while a Save is on its way.
 */
export function useCalibrationNote(scope: SettingsScope, path: string): GlobalNote | null {
  const { t } = useTranslation('core');
  const api = useApi();
  const [calibration, setCalibration] = useState<FaceCalibration | null>(null);
  const [accepting, setAccepting] = useState(false);
  const failures = useSaveFailures();
  const { savedCount } = scope;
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
  }, [api, savedCount]);
  if (calibration === null) return null;
  const lines: string[] = [];
  if (!calibration.calibrated) lines.push(t('faces.notCalibrated'));
  else if (
    calibration.calibratedThreshold !== null &&
    !sameThreshold(calibration.calibratedThreshold, calibration.current)
  ) {
    lines.push(t('faces.setByHand'));
  } else if (calibration.calibratedAt !== null) {
    lines.push(t('faces.calibratedOn', { date: formatDate(calibration.calibratedAt) }));
  }
  const proposed =
    calibration.rule !== null && calibration.proposed !== null ? calibration.proposed : null;
  if (proposed !== null) {
    const percent = formatPercent(proposed);
    lines.push(
      calibration.rule === 'raise'
        ? t('faces.calibrationRaise', { percent })
        : t('faces.calibrationLower', { percent }),
    );
  } else if (calibration.rule === null && calibration.lowerNeeds !== null) {
    lines.push(t('faces.calibrationLowerNeeds', { count: calibration.lowerNeeds }));
  }
  if (lines.length === 0) return null;
  const accept = (threshold: number) => {
    setAccepting(true);
    api.acceptFaceCalibration(threshold).then(
      (answer) => {
        setAccepting(false);
        failures.succeed('accept');
        setCalibration(answer);
        // A leftover edit equal to the old value would show it, and a Save would put it back. Only
        // that edit goes: the layer's other refusals and its notice stay.
        if (scope.draft[path] !== undefined) scope.forget(path);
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
  const edited = scope.changed([path]).length > 0;
  const why = edited
    ? t('faces.calibrationAcceptAfterEdit')
    : scope.pending
      ? t('faces.calibrationAcceptAfterSave')
      : undefined;
  const button =
    proposed === null ? null : (
      <Button
        variant="text"
        waiting={accepting}
        disabled={why !== undefined}
        aria-description={why}
        saveFailure={failures.of('accept')}
        onClick={() => {
          accept(proposed);
        }}
      >
        {t('faces.calibrationAccept', { percent: formatPercent(proposed) })}
      </Button>
    );
  return {
    words: lines.map((line) => <span key={line}>{line}</span>),
    action: (
      <>
        {/* Always in its span, so the button stays the same element as its reason comes and goes. */}
        {button !== null && <span title={why}>{button}</span>}
        {failures.announcer}
      </>
    ),
  };
}
