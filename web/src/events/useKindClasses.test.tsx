import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { EventKind } from '../api/types';
import { useEventKinds } from './useKindClasses';

function apiAnswering(answers: EventKind[][]) {
  let call = 0;
  const listEventKinds = vi.fn(() =>
    Promise.resolve(answers[Math.min(call++, answers.length - 1)] ?? []),
  );
  const api = { listEventKinds } as unknown as ApiClient;
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  return { listEventKinds, wrapper };
}

const MOTION: EventKind = { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' };
const NEW: EventKind = {
  source: 'onvif_profile_t',
  kind: 'vendor.RuleEngine/Loitering',
  class: 'alarm',
};

test('a kind met without a class asks for the kinds again, once and a moment later', async () => {
  const { listEventKinds, wrapper } = apiAnswering([[MOTION], [MOTION, NEW]]);
  const { result } = renderHook(() => useEventKinds(), { wrapper });
  await waitFor(() => {
    expect(result.current.settled).toBe(true);
  });
  expect(listEventKinds).toHaveBeenCalledTimes(1);

  // A known kind asks nothing; an unknown one, met twice, asks once.
  result.current.note('onvif_profile_t', 'motion');
  result.current.note(NEW.source, NEW.kind);
  result.current.note(NEW.source, NEW.kind);
  await waitFor(
    () => {
      expect(result.current.classes.get(`${NEW.source}.${NEW.kind}`)).toBe('alarm');
    },
    { timeout: 3000 },
  );
  expect(listEventKinds).toHaveBeenCalledTimes(2);

  // Still unknown after that answer: not asked about again.
  result.current.note('onvif_profile_t', 'vendor.Never/Listed');
  result.current.note('onvif_profile_t', 'vendor.Never/Listed');
  await waitFor(
    () => {
      expect(listEventKinds).toHaveBeenCalledTimes(3);
    },
    { timeout: 3000 },
  );
  await new Promise((resolve) => setTimeout(resolve, 1500));
  expect(listEventKinds).toHaveBeenCalledTimes(3);
});

test('a screen that draws no marks asks for nothing', () => {
  const { listEventKinds, wrapper } = apiAnswering([[MOTION]]);
  renderHook(() => useEventKinds(false), { wrapper });
  expect(listEventKinds).not.toHaveBeenCalled();
});
