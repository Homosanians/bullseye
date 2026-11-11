import { renderHook, waitFor } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import type { EventHit } from '../../api/types';
import { useLinkedEvent, type LinkRequest, type LinkedEvent } from './useLinkedEvent';

test('a link opened again is asked again, never answered from the last failure', async () => {
  const hit = { event: { id: 'e1' } } as unknown as EventHit;
  const getEventHit = vi
    .fn<(id: string) => Promise<EventHit>>()
    .mockRejectedValueOnce(new Error('offline'))
    .mockResolvedValueOnce(hit);
  const api = { getEventHit } as unknown as ApiClient;
  const first: LinkRequest = { id: 'e1' };
  const { result, rerender } = renderHook<LinkedEvent | null, { link: LinkRequest | null }>(
    ({ link }) => useLinkedEvent(api, link),
    {
      initialProps: { link: first },
    },
  );
  await waitFor(() => {
    expect(result.current?.state).toBe('failed');
  });

  rerender({ link: null });
  rerender({ link: { id: 'e1' } });
  expect(result.current?.state).toBe('loading');
  await waitFor(() => {
    expect(result.current).toEqual({ id: 'e1', state: 'found', hit });
  });
  expect(getEventHit).toHaveBeenCalledTimes(2);
});
