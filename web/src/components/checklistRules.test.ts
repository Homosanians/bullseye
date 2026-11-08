import { expect, test } from 'vitest';
import { choiceLocked, readAloneOrSome, toggleChoice, writeAloneOrSome } from './checklistRules';

const ORDER = ['motion', 'camera_events', 'sound'];
const WAKE = { alone: 'always', otherwise: ['motion'], order: ORDER };

test('ticked choices keep the order of the choices, and the last ticked one cannot be unticked', () => {
  expect(toggleChoice(ORDER, new Set(['sound']), 'motion', true, { keepOne: true })).toEqual([
    'motion',
    'sound',
  ]);
  expect(toggleChoice(ORDER, new Set(['motion']), 'motion', false, { keepOne: true })).toBeNull();
  expect(toggleChoice(ORDER, new Set(['motion']), 'motion', false, {})).toEqual([]);
});

test('only the last ticked choice is locked, and only when one must stay', () => {
  expect(choiceLocked('motion', new Set(['motion']), { keepOne: true })).toBe(true);
  expect(choiceLocked('motion', new Set(['motion', 'sound']), { keepOne: true })).toBe(false);
  expect(choiceLocked('motion', new Set(['motion']), {})).toBe(false);
});

test('the alone value and the set are read from one wire list, the set in the shown order', () => {
  expect(readAloneOrSome(['always'], WAKE)).toEqual({ alone: true, some: [] });
  expect(readAloneOrSome(['sound', 'motion'], WAKE)).toEqual({
    alone: false,
    some: ['motion', 'sound'],
  });
  expect(readAloneOrSome(null, WAKE)).toEqual({ alone: false, some: [] });
});

test('the alone choice goes on the wire by itself, a set in the shown order', () => {
  expect(writeAloneOrSome(true, ['motion'], WAKE)).toEqual(['always']);
  expect(writeAloneOrSome(false, ['sound', 'camera_events'], WAKE)).toEqual([
    'camera_events',
    'sound',
  ]);
});
