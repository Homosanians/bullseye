/*
 * The PTZ move modes as a camera's settings offer them (`ptz.move_mode`, PTZ round 2; per camera only). Pure, so that it is tested on its own.
 */

/** One choice of the move mode. */
export interface MoveModeChoice {
  value: string;
  label: string;
  disabled?: boolean;
}

export const PTZ_MOVE_MODE_CHOICES: readonly MoveModeChoice[] = [
  { value: 'auto', label: 'Auto' },
  { value: 'generic', label: 'Generic' },
  { value: 'fov', label: 'FOV' },
  { value: 'absolute', label: 'Absolute' },
];

/**
 * The move modes a camera's Settings offer (review of round 2, I3): Auto and the modes its node supports (`moveModes`). The camera's choice of a
 * mode it lacks stays shown, marked, until it is changed. `moveModes` undefined (an older box): every mode.
 */
export function moveModeChoices(
  moveModes: readonly string[] | undefined,
  value: string,
): readonly MoveModeChoice[] {
  if (moveModes === undefined) return PTZ_MOVE_MODE_CHOICES;
  const choices: MoveModeChoice[] = PTZ_MOVE_MODE_CHOICES.filter(
    (choice) => choice.value === 'auto' || moveModes.includes(choice.value),
  );
  if (value !== 'auto' && !moveModes.includes(value)) {
    const label = PTZ_MOVE_MODE_CHOICES.find((choice) => choice.value === value)?.label ?? value;
    choices.push({ value, label: `${label} (not supported)`, disabled: true });
  }
  return choices;
}
