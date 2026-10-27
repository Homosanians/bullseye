/*
 * The PTZ move modes as the settings offer them (`ptz.move_mode`, PTZ round 2). Pure, so that it is tested on its own.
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
 * The move modes a camera's Settings offer (review of round 2, I3): Auto and the modes its node supports (`moveModes`). A box-wide mode the
 * camera lacks is in force as Auto (the box falls back), and says so on Auto; the camera's own choice of a mode it lacks stays shown, marked, until
 * it is changed. `moveModes` undefined (the box-wide settings, an older box): every mode.
 */
export function moveModeChoices(
  moveModes: readonly string[] | undefined,
  value: string,
  own: boolean,
): { choices: readonly MoveModeChoice[]; shownAs: (value: string) => string } {
  if (moveModes === undefined) return { choices: PTZ_MOVE_MODE_CHOICES, shownAs: (text) => text };
  const lacked = value !== 'auto' && !moveModes.includes(value);
  const labelOf = (mode: string) =>
    PTZ_MOVE_MODE_CHOICES.find((choice) => choice.value === mode)?.label ?? mode;
  const choices: MoveModeChoice[] = PTZ_MOVE_MODE_CHOICES.filter(
    (choice) => choice.value === 'auto' || moveModes.includes(choice.value),
  ).map((choice) =>
    choice.value === 'auto' && lacked && !own
      ? { ...choice, label: `Auto (${labelOf(value)} not supported)` }
      : choice,
  );
  if (lacked && own) {
    choices.push({ value, label: `${labelOf(value)} (not supported)`, disabled: true });
  }
  return { choices, shownAs: (text) => (lacked && !own ? 'auto' : text) };
}
