/*
 * Review of PTZ round 2, I3: a camera's Settings offer only the move modes it supports. The move mode is per camera only.
 */
import { expect, test } from 'vitest';
import { moveModeChoices, PTZ_MOVE_MODE_CHOICES } from './ptzMoveModes';

const values = (choices: readonly { value: string; disabled?: boolean }[]) =>
  choices.filter((choice) => choice.disabled !== true).map((choice) => choice.value);

test('a camera is offered Auto and the modes its node supports, and nothing else', () => {
  expect(values(moveModeChoices(['absolute'], 'auto'))).toEqual(['auto', 'absolute']);
});

test('the camera’s choice of a mode it lacks stays shown, marked and not choosable again', () => {
  const choices = moveModeChoices(['fov'], 'absolute');
  expect(choices.at(-1)).toEqual({
    value: 'absolute',
    label: 'Absolute (not supported)',
    disabled: true,
  });
  expect(choices[0]?.label).toBe('Auto');
});

test('without the camera’s modes (an older box) every mode is offered', () => {
  expect(moveModeChoices(undefined, 'fov')).toEqual(PTZ_MOVE_MODE_CHOICES);
});

test('the removed generic mode from an older box is shown marked and not choosable, whether or not the box lists its modes', () => {
  const marked = { value: 'generic', label: 'generic (not supported)', disabled: true };
  expect(moveModeChoices(['generic', 'fov'], 'generic')).toEqual([
    { value: 'auto', label: 'Auto' },
    { value: 'fov', label: 'FOV' },
    marked,
  ]);
  expect(moveModeChoices(undefined, 'generic').at(-1)).toEqual(marked);
  expect(values(moveModeChoices(undefined, 'generic'))).toEqual(['auto', 'fov', 'absolute']);
});
