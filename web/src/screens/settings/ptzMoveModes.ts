/*
 * The PTZ move modes as a camera's settings offer them (`ptz.move_mode`, PTZ round 2; per camera only). Pure, so that it is tested on its own.
 * The owner removed the generic mode on 2026-10-29; an older box that still answers `generic` has it shown as an unknown mode, marked.
 */

/** One choice of the move mode. */
export interface MoveModeChoice {
  value: string;
  label: string;
  disabled?: boolean;
}

export const PTZ_MOVE_MODE_CHOICES: readonly MoveModeChoice[] = [
  { value: 'auto', label: 'Auto' },
  { value: 'fov', label: 'FOV' },
  { value: 'absolute', label: 'Absolute' },
];

/**
 * The move modes a camera's Settings offer (review of round 2, I3): Auto and the modes its node supports (`moveModes`). The camera's choice of a
 * mode it lacks, or of a mode this page does not know, stays shown, marked, until it is changed. `moveModes` undefined (an older box): every mode.
 */
export function moveModeChoices(
  moveModes: readonly string[] | undefined,
  value: string,
): readonly MoveModeChoice[] {
  const choices: MoveModeChoice[] =
    moveModes === undefined
      ? [...PTZ_MOVE_MODE_CHOICES]
      : PTZ_MOVE_MODE_CHOICES.filter(
          (choice) => choice.value === 'auto' || moveModes.includes(choice.value),
        );
  if (!choices.some((choice) => choice.value === value)) {
    const label = PTZ_MOVE_MODE_CHOICES.find((choice) => choice.value === value)?.label ?? value;
    choices.push({ value, label: `${label} (not supported)`, disabled: true });
  }
  return choices;
}
