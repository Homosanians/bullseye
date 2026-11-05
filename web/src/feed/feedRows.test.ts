import { expect, test } from 'vitest';
import { sameWords } from './feedRows';

test('a rule named as its camera is the same words, whatever the case and the spaces round them', () => {
  expect(sameWords('Dune', 'Dune')).toBe(true);
  expect(sameWords(' dune ', 'DUNE')).toBe(true);
  expect(sameWords('Front  door', 'front door')).toBe(true);
  expect(sameWords('Dune people', 'Dune')).toBe(false);
  expect(sameWords('Dune', '')).toBe(false);
  expect(sameWords(undefined, 'Dune')).toBe(false);
});
