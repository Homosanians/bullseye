import { render, waitFor } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import { ApiContext } from '../api/context';
import type { ApiClient } from '../api/client';
import { toWire, type EditZone } from '../screens/zones/zoneDraft';
import { PrivacyMaskLayer } from './PrivacyMaskLayer';
import { forgetPrivacyMasks, usePrivacyMasks } from './privacyMasks';

const WINDOW = [
  [
    { x: 0.5, y: 0 },
    { x: 1, y: 0 },
    { x: 1, y: 0.5 },
  ],
];

test('a mask is drawn on the picture where place puts it, in the privacy black', () => {
  const { getByTestId } = render(
    <div>
      <PrivacyMaskLayer
        masks={WINDOW}
        place={(point) => ({ x: point.x * 200, y: point.y * 100 })}
      />
    </div>,
  );
  const layer = getByTestId('privacy-mask-layer');
  const polygon = layer.querySelector('polygon');
  expect(polygon?.getAttribute('points')).toBe('100,0 200,0 200,50');
  expect(layer.getAttribute('aria-hidden')).toBe('true');
  expect(layer.hasAttribute('data-pending')).toBe(false);
});

test('masks not known yet cover the whole picture, and none draws nothing', () => {
  const pending = render(
    <div>
      <PrivacyMaskLayer masks={null} />
    </div>,
  );
  const layer = pending.getByTestId('privacy-mask-layer');
  expect(layer.hasAttribute('data-pending')).toBe(true);
  expect(layer.querySelector('rect')?.getAttribute('width')).toBe('100%');

  const none = render(
    <div>
      <PrivacyMaskLayer masks={[]} />
    </div>,
  );
  expect(none.container.querySelector('[data-testid="privacy-mask-layer"]')).toBeNull();
});

function Probe({ cameraId }: { cameraId: string }) {
  const masks = usePrivacyMasks(cameraId);
  return <span data-testid="probe">{masks === null ? 'pending' : String(masks.length)}</span>;
}

test('a player reads the masks of its camera from their route, covered until then, and again after a save', async () => {
  const getPrivacyMasks = vi.fn((id: string) =>
    Promise.resolve(id === 'gate' ? WINDOW.map((mask) => [...mask]) : []),
  );
  const api = { getPrivacyMasks } as unknown as ApiClient;
  const view = render(
    <ApiContext.Provider value={api}>
      <Probe cameraId="gate" />
    </ApiContext.Provider>,
  );
  expect(view.getByTestId('probe').textContent).toBe('pending');
  await waitFor(() => {
    expect(view.getByTestId('probe').textContent).toBe('1');
  });

  forgetPrivacyMasks(api);
  view.rerender(
    <ApiContext.Provider value={api}>
      <Probe cameraId="yard" />
    </ApiContext.Provider>,
  );
  await waitFor(() => {
    expect(view.getByTestId('probe').textContent).toBe('0');
  });
  // The save makes the open player of gate read again too.
  expect(getPrivacyMasks.mock.calls.map(([id]) => id)).toEqual(['gate', 'gate', 'yard']);
});

test('masks that cannot be read (a camera not answered, the box away) keep the picture covered', async () => {
  const api = {
    getPrivacyMasks: () => Promise.reject(new Error('not found')),
  } as unknown as ApiClient;
  const view = render(
    <ApiContext.Provider value={api}>
      <Probe cameraId="gate" />
    </ApiContext.Provider>,
  );
  await new Promise((resolve) => setTimeout(resolve, 10));
  expect(view.getByTestId('probe').textContent).toBe('pending');
});

test('an open player gets a mask drawn meanwhile: on a save here at once, from elsewhere within the keep time', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  try {
    let masks: { x: number; y: number }[][] = [];
    const api = { getPrivacyMasks: vi.fn(() => Promise.resolve(masks)) } as unknown as ApiClient;
    const view = render(
      <ApiContext.Provider value={api}>
        <Probe cameraId="gate" />
      </ApiContext.Provider>,
    );
    await waitFor(() => {
      expect(view.getByTestId('probe').textContent).toBe('0');
    });

    // Saved in this tab: the players read again at once.
    masks = WINDOW.map((mask) => [...mask]);
    forgetPrivacyMasks(api);
    await waitFor(() => {
      expect(view.getByTestId('probe').textContent).toBe('1');
    });

    // Removed in another tab: seen after the keep time, with no save heard here.
    masks = [];
    await vi.advanceTimersByTimeAsync(31_000);
    await waitFor(() => {
      expect(view.getByTestId('probe').textContent).toBe('0');
    });
  } finally {
    vi.useRealTimers();
  }
});

test('a privacy mask goes to the box with no labels and no size', () => {
  const zone: EditZone = {
    key: 'k',
    id: '',
    name: 'Window',
    kind: 'privacy_mask',
    points: WINDOW[0] ?? [],
    labels: ['person'],
    minBoxHeight: 4,
    color: 'series-2',
  };
  expect(toWire(zone)).toMatchObject({ kind: 'privacy_mask', labels: [], minBoxHeight: null });
});
