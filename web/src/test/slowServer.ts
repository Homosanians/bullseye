import { act, waitFor } from '@testing-library/react';
import { expect } from 'vitest';
import { createApiClient, type ApiClient } from '../api/client';
import { createMockControlPlane } from '../api/mock';

/** The mock server, one of its writes waiting until it is told to answer: a slow network, held still. */
export function slowServer(slow: keyof ApiClient) {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  const write = (...of: unknown[]) => (api[slow] as (...of: unknown[]) => Promise<unknown>)(...of);
  const waiting: {
    answer: () => void;
    give: (value: unknown) => void;
    refuse: (error: unknown) => void;
  }[] = [];
  const sent: unknown[][] = [];
  const held: ApiClient = {
    ...api,
    [slow]: (...of: unknown[]) =>
      new Promise((resolve, reject) => {
        sent.push(of);
        waiting.push({
          answer: () => {
            write(...of).then(resolve, reject);
          },
          give: resolve,
          refuse: reject,
        });
      }),
  };
  /** Ends every write that waits, and lets the page take the answers. */
  const end = async (how: (one: (typeof waiting)[number]) => void) => {
    await waitFor(() => {
      expect(waiting).not.toHaveLength(0);
    });
    await act(async () => {
      waiting.splice(0).forEach(how);
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
  };
  return {
    api: held,
    /** What each call was given, in order: also those that still wait. */
    sent,
    answer: () =>
      end((one) => {
        one.answer();
      }),
    /** Answers with this, as a server that did not take all of it as asked. */
    answerWith: (value: unknown) =>
      end((one) => {
        one.give(value);
      }),
    refuse: (error: unknown) =>
      end((one) => {
        one.refuse(error);
      }),
  };
}
