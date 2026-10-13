import { ApiError, MalformedResponseError, NetworkError } from '../api/client';

/** What to tell the user about a failed call. */
export interface ErrorMessage {
  /** The problem's type URI when the server sent one; screens branch on it. */
  type?: string;
  title: string;
  detail?: string;
  hints?: string[];
}

/**
 * The three ways a call fails need different words: "could not be reached" is true
 * only when no answer arrived, and would send the user to check a cable when the
 * real cause is a proxy's HTML page or an app and a server of different versions.
 */
export function describeError(error: unknown): ErrorMessage {
  if (error instanceof ApiError) return error.problem;
  if (error instanceof NetworkError) {
    return {
      title: 'The server could not be reached',
      detail: 'Check that the box is on and that this device is on its network.',
    };
  }
  if (error instanceof MalformedResponseError) {
    return {
      title: 'The server sent an answer this app does not understand',
      detail:
        'Reload the page. If it happens again, the app and the server may be of different versions.',
    };
  }
  return { title: 'Something went wrong in the app' };
}
