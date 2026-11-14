/*
 * The ways autotrack may move a camera (`autotrack.move_mode`, 1k D6; per camera only), as the camera's Autotrack group offers them.
 * Pure, so that it is tested on its own.
 */
import type { PtzResponse } from '../../api/types';
import type { MoveModeChoice } from './ptzMoveModes';

export const AUTOTRACK_MODE_CHOICES: readonly MoveModeChoice[] = [
  { value: 'auto', label: 'Auto' },
  { value: 'steps', label: 'Steps' },
  { value: 'continuous', label: 'Continuous' },
];

/** True where the response measurement found continuous moves, with the speeds to drive them by, on at least one axis. */
export const continuousMeasured = (response: PtzResponse | null | undefined): boolean =>
  response != null && (response.panContinuous || response.tiltContinuous);

/**
 * The modes offered: Auto and Steps always; Continuous only once the response measurement found continuous moves that work (the box refuses
 * it before). A saved Continuous the camera no longer has stays shown, marked and not choosable again, until it is changed.
 */
export function autotrackModeChoices(
  response: PtzResponse | null | undefined,
  value: string,
): readonly MoveModeChoice[] {
  const measured = continuousMeasured(response);
  const choices = AUTOTRACK_MODE_CHOICES.filter(
    (choice) => choice.value !== 'continuous' || measured,
  );
  if (value !== '' && !choices.some((choice) => choice.value === value)) {
    const label = AUTOTRACK_MODE_CHOICES.find((choice) => choice.value === value)?.label ?? value;
    choices.push({ value, label: `${label} (not measured)`, disabled: true });
  }
  return choices;
}
