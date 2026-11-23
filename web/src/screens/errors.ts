import { ApiError, MalformedResponseError, NetworkError } from '../api/client';
import type { ProblemProfile } from '../api/types';

/** What to tell the user about a failed call. */
export interface ErrorMessage {
  /** The problem's type URI when the server sent one; screens branch on it. */
  type?: string;
  title: string;
  detail?: string;
  hints?: string[];
  /** The profiles of a camera that were left out, each with the check that failed (`AdoptProblem` shows them). */
  profiles?: ProblemProfile[];
}

/**
 * The three ways a call fails need different words: "could not be reached" is true
 * only when no answer arrived, and would send the user to check a cable when the
 * real cause is a proxy's HTML page or an app and a server of different versions.
 */
export function describeError(error: unknown): ErrorMessage {
  if (error instanceof ApiError) return error.problem;
  // The words of the connection state (patterns/feedback.md, Connection): a load shows them as
  // its centred LoadFailure; an action that got no answer (a save, a sign-in) says them inline.
  if (error instanceof NetworkError) {
    return {
      title: "Can't reach Bullseye",
      detail: 'Bullseye is starting or the network is down.',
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
