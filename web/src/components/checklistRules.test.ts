import { expect, test } from 'vitest';
import { choiceLocked, toggleChoice } from './checklistRules';

const ORDER = ['always', 'motion', 'camera_events', 'sound'];
const RULES = { exclusive: { value: 'always', otherwise: ['motion'] }, keepOne: true };

test('ticking the alone choice clears the others, and unticking it goes back to its otherwise', () => {
  expect(toggleChoice(ORDER, new Set(['motion', 'sound']), 'always', true, RULES)).toEqual([
    'always',
  ]);
  expect(toggleChoice(ORDER, new Set(['always']), 'always', false, RULES)).toEqual(['motion']);
});

test('others keep the order of the choices, and the last ticked one cannot be unticked', () => {
  expect(toggleChoice(ORDER, new Set(['sound']), 'motion', true, RULES)).toEqual([
    'motion',
    'sound',
  ]);
  expect(toggleChoice(ORDER, new Set(['motion']), 'motion', false, RULES)).toBeNull();
});

test('the others are locked while the alone choice is ticked, and so is the last ticked one', () => {
  expect(choiceLocked('motion', new Set(['always']), RULES)).toBe(true);
  expect(choiceLocked('always', new Set(['always']), RULES)).toBe(false);
  expect(choiceLocked('motion', new Set(['motion']), RULES)).toBe(true);
  expect(choiceLocked('motion', new Set(['motion', 'sound']), RULES)).toBe(false);
});
