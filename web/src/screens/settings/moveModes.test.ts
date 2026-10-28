/*
 * Review of PTZ round 2, I3: a camera's Settings offer only the move modes it supports, and a box-wide mode it lacks is in force as Auto.
 */
import { expect, test } from 'vitest';
import { moveModeChoices, PTZ_MOVE_MODE_CHOICES } from './ptzMoveModes';

const values = (choices: readonly { value: string; disabled?: boolean }[]) =>
  choices.filter((choice) => choice.disabled !== true).map((choice) => choice.value);

test('a camera is offered Auto and the modes its node supports, and nothing else', () => {
  expect(values(moveModeChoices(['generic', 'absolute'], 'auto', false).choices)).toEqual([
    'auto',
    'generic',
    'absolute',
  ]);
});

test('a box-wide mode the camera lacks is shown as Auto, and Auto says why', () => {
  const { choices, shownAs } = moveModeChoices(['generic'], 'fov', false);
  expect(shownAs('fov')).toBe('auto');
  expect(choices[0]?.label).toBe('Auto (FOV not supported)');
  expect(values(choices)).toEqual(['auto', 'generic']);
});

test('the camera’s own choice of a mode it lacks stays shown, marked and not choosable again', () => {
  const { choices, shownAs } = moveModeChoices(['generic'], 'absolute', true);
  expect(shownAs('absolute')).toBe('absolute');
  expect(choices.at(-1)).toEqual({
    value: 'absolute',
    label: 'Absolute (not supported)',
    disabled: true,
  });
  expect(choices[0]?.label).toBe('Auto');
});

test('without the camera’s modes (the box-wide settings, an older box) every mode is offered', () => {
  expect(moveModeChoices(undefined, 'fov', false).choices).toEqual(PTZ_MOVE_MODE_CHOICES);
});
