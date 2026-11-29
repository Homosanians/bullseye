import { expect, test, vi } from 'vitest';
import { cameraSettingsOnce, cameraSettingsAsked } from './RetentionAutomatic';

test('the shared camera settings read keeps no expired answers and none from other refreshes', () => {
  const api = { getCameraSettings: vi.fn(() => Promise.resolve({ values: [] })) };
  vi.useFakeTimers();
  try {
    for (const id of ['a', 'b', 'c']) void cameraSettingsOnce(api as never, id, 0);
    expect(cameraSettingsAsked(api as never)).toBe(3);
    void cameraSettingsOnce(api as never, 'a', 0);
    expect(api.getCameraSettings).toHaveBeenCalledTimes(3);
    // A save moves the refresh: the old answers go.
    void cameraSettingsOnce(api as never, 'a', 1);
    expect(cameraSettingsAsked(api as never)).toBe(1);
    // Expired answers go too.
    vi.advanceTimersByTime(5000);
    void cameraSettingsOnce(api as never, 'b', 1);
    expect(cameraSettingsAsked(api as never)).toBe(1);
  } finally {
    vi.useRealTimers();
  }
});
