import { renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ModuleInfo } from '../../api/types';
import { MODULES_CHANGED } from '../../modules/useModules';
import { MODEL_LIBRARY_FAST_MS } from './ModelLibrary';
import { useDownloadProgress } from './ModuleModels';

const asked = vi.fn();

beforeEach(() => {
  vi.useFakeTimers();
  asked.mockClear();
  window.addEventListener(MODULES_CHANGED, asked);
});

afterEach(() => {
  window.removeEventListener(MODULES_CHANGED, asked);
  vi.useRealTimers();
});

const withDownload = (running: boolean) =>
  [
    { modelDownload: running ? { size: 9, done: 1, models: 1, running, failed: null } : null },
  ] as unknown as ModuleInfo[];

test('the modules are read once more after the download ends, and not again', () => {
  const { rerender } = renderHook(
    ({ running }) => {
      useDownloadProgress(withDownload(running));
    },
    { initialProps: { running: true } },
  );
  vi.advanceTimersByTime(MODEL_LIBRARY_FAST_MS * 2);
  expect(asked).toHaveBeenCalledTimes(2);

  // The read that says it ended may have caught the last model between arriving and being listed.
  rerender({ running: false });
  vi.advanceTimersByTime(MODEL_LIBRARY_FAST_MS * 5);
  expect(asked).toHaveBeenCalledTimes(3);
});

test('modules with no download running are not read again', () => {
  renderHook(() => {
    useDownloadProgress(withDownload(false));
  });
  vi.advanceTimersByTime(MODEL_LIBRARY_FAST_MS * 5);
  expect(asked).not.toHaveBeenCalled();
});
