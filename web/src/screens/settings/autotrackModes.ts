/*
 * The ways autotrack may move a camera (`autotrack.move_mode`, 1k D6; per camera only), as the camera's Autotrack group offers them.
 * Pure, so that it is tested on its own; the words come from the caller (the core catalog's `autotrackSettings.*`).
 */
import type { PtzResponse } from '../../api/types';
import type { MoveModeChoice } from './ptzMoveModes';

/** The words of the modes, and of a saved mode the camera was not measured to take. */
export interface AutotrackModeWords {
  auto: string;
  steps: string;
  continuous: string;
  /** "Continuous (not measured)", from the mode's own words. */
  notMeasured: (mode: string) => string;
}

export const AUTOTRACK_MODES = ['auto', 'steps', 'continuous'] as const;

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
  words: AutotrackModeWords,
): readonly MoveModeChoice[] {
  const measured = continuousMeasured(response);
  const label = (mode: string) =>
    mode === 'auto'
      ? words.auto
      : mode === 'steps'
        ? words.steps
        : mode === 'continuous'
          ? words.continuous
          : mode;
  const choices: MoveModeChoice[] = AUTOTRACK_MODES.filter(
    (mode) => mode !== 'continuous' || measured,
  ).map((mode) => ({ value: mode, label: label(mode) }));
  if (value !== '' && !choices.some((choice) => choice.value === value)) {
    choices.push({ value, label: words.notMeasured(label(value)), disabled: true });
  }
  return choices;
}
