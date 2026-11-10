import { ApiError } from '../../api/client';
import { describeError } from '../../screens/errors';

/** What the box said of one field, or null: a refused name is said under its field. */
export function fieldRefusal(error: unknown, path: string): string | null {
  if (!(error instanceof ApiError)) return null;
  return error.problem.errors?.find((one) => one.path === path)?.message ?? null;
}

/** Why the box refused, in its words: marked on the button that asked (README rule 23). */
export const reasonOf = (error: unknown): string => describeError(error).title;
