import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { FilterSummary } from '../api/types';
import type { Filters } from './useFilters';
import { useFilterSummary } from './useFilterSummary';

const LIST = { loaded: true, failed: false, filters: [], places: [] } as unknown as Filters;

const ROW: FilterSummary = {
  filterId: 'door',
  count: 3,
  capped: false,
  notifiesMe: false,
  notifiesEveryone: false,
  rules: [{ kind: 'priority', on: true, offUntil: null, level: 'urgent' }],
};

test('a busy box (429) is asked again after its Retry-After, as the preview is', async () => {
  let asked = 0;
  const api = createApiClient({
    fetch: () => {
      asked += 1;
      return Promise.resolve(
        asked === 1
          ? new Response(JSON.stringify({ type: 'about:blank', title: 'Busy', status: 429 }), {
              status: 429,
              headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '1' },
            })
          : new Response(JSON.stringify([ROW]), {
              status: 200,
              headers: { 'Content-Type': 'application/json' },
            }),
      );
    },
  });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  const { result } = renderHook(() => useFilterSummary(LIST), { wrapper });
  await waitFor(
    () => {
      expect(result.current.get('door')?.count).toBe(3);
    },
    { timeout: 3000 },
  );
  expect(asked).toBe(2);
});
