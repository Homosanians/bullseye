import { expect, test } from 'vitest';
import { ApiError } from '../../api/client';
import { PROBLEM_MODULE_OFF, PROBLEM_VALIDATION } from '../../api/types';
import { searchModuleOff, searchRefusalOf } from './searchRefusal';

test('a refused plate is found among every field error, not only the first', () => {
  const error = new ApiError({
    type: PROBLEM_VALIDATION,
    title: 'The request cannot be used as it is',
    status: 422,
    errors: [
      { path: 'limit', message: 'At most 200.' },
      { path: 'text', message: 'Give some letters or digits.' },
    ],
  });
  expect(searchRefusalOf(error)).toBe('text');
});

test('a module that is off is its own refusal, naming the module, never the plate', () => {
  const error = new ApiError({
    type: PROBLEM_MODULE_OFF,
    title: 'Licence plates is off',
    status: 409,
    module: 'plates',
    errors: [{ path: 'text', message: 'The condition needs its module switched on.' }],
  });
  expect(searchModuleOff(error)).toBe('plates');
  expect(searchRefusalOf(error)).toBeNull();
});
