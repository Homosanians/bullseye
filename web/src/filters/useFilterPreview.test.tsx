import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { FilterConditions } from '../api/types';
import { useFilterPreview } from './useFilterPreview';

const A: FilterConditions = {
  version: 1,
  all: [{ kind: 'label', include: ['person'], leaveOut: [] }],
};
const B: FilterConditions = {
  version: 1,
  all: [{ kind: 'label', include: ['vehicle'], leaveOut: [] }],
};

test("a draft's preview no longer wanted is aborted, so it frees the box's preview slot", async () => {
  const signals: AbortSignal[] = [];
  const api = createApiClient({
    fetch: (_input, init) => {
      if (init?.signal) signals.push(init.signal);
      // Never answers: only the abort ends it.
      return new Promise<Response>(() => undefined);
    },
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  const { rerender } = renderHook(({ draft }) => useFilterPreview('door', draft, true), {
    wrapper,
    initialProps: { draft: A },
  });
  await waitFor(
    () => {
      expect(signals).toHaveLength(1);
    },
    { timeout: 2000 },
  );
  rerender({ draft: B });
  expect(signals[0]?.aborted).toBe(true);
});
