import { render, renderHook, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { positionOf, spanOf, type ScaleView } from '../timeScale';
import { OfflineBands } from './OfflineBands';
import { clipBands, labelTop, useOfflineBands, type OfflineBand } from './useOfflineBands';

const NOW = Date.parse('2026-10-13T13:30:00Z');
const MINUTE = 60_000;
const at = (hhmm: string) => Date.parse(`2026-10-13T${hhmm}:00Z`);

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

const band = (startMs: number, endMs: number, label = 'Lost power'): OfflineBand => ({
  id: 'outage-1',
  startMs,
  endMs,
  label,
  kind: 'bullseye',
});

/** Half an hour (zoom 2) down a standing scale of 600 px: twenty pixels a minute from 13:15. */
const VIEW: ScaleView = { topMs: at('13:15'), zoom: 2 };
const HEIGHT = 600;
const INSET = 12;

function draw(bands: OfflineBand[], footage: { startMs: number; endMs: number }[] = []) {
  return render(
    <div>
      <OfflineBands
        bands={bands}
        footage={footage}
        view={VIEW}
        height={HEIGHT}
        inset={INSET}
        horizontal={false}
      />
    </div>,
  );
}

test('a band covers its whole stretch', () => {
  expect(spanOf(VIEW)).toBe(30 * MINUTE);
  draw([band(at('13:02'), at('13:08'))]);
  const drawn = screen.getByTestId('offline-band');
  const top = positionOf(at('13:08'), VIEW, HEIGHT);
  const bottom = positionOf(at('13:02'), VIEW, HEIGHT);
  expect(drawn.style.top).toBe(`${String(top + INSET)}px`);
  expect(drawn.style.height).toBe(`${String(bottom - top)}px`);
  expect(drawn.style.top).toBe('152px');
  expect(drawn.style.height).toBe('120px');
});

test('the label stays in the visible part of a band', () => {
  // Above the view and into it: the words are at the view's top.
  expect(labelTop(-500, 300, 0, 800, 20)).toBe(0);
  // Only its last 120 px are on screen: the words are in them.
  const tail = labelTop(-500, 120, 0, 800, 20);
  expect(tail).toBeGreaterThanOrEqual(0);
  expect(tail).toBeLessThanOrEqual(100);
  // All of it on screen: the words are at its top.
  expect(labelTop(200, 400, 0, 800, 20)).toBe(200);
});

test('the label of a band that starts above the view is drawn at the view top', () => {
  draw([band(at('12:00'), at('13:10'))]);
  const drawn = screen.getByTestId('offline-band');
  // Clipped to the view: its drawn part starts at the scale's top (after the inset).
  expect(drawn.style.top).toBe(`${String(positionOf(at('13:10'), VIEW, HEIGHT) + INSET)}px`);
  expect(screen.getByTestId('offline-band-label').style.top).toBe('0px');
  // Starting above the view: drawn from the view's top, words there too.
  draw([{ ...band(at('12:00'), at('13:30')), id: 'outage-2' }]);
  const [, early] = screen.getAllByTestId('offline-band');
  expect(early?.style.top).toBe(`${String(INSET)}px`);
  expect(early?.style.height).toBe(`${String(HEIGHT)}px`);
});

test('a band shorter than its label shows a thin labelled row', () => {
  // Twelve seconds at twenty pixels a minute: 4 px.
  draw([band(at('13:05'), at('13:05') + 12_000, 'Stopped')]);
  const drawn = screen.getByTestId('offline-band');
  expect(drawn.style.height).toBe('4px');
  expect(drawn).toHaveAttribute('data-row');
  expect(screen.getAllByTestId('offline-band-label')).toHaveLength(1);
  expect(screen.getByText('Stopped')).toBeInTheDocument();
});

test('a band is cut around footage inside it', () => {
  const parts = clipBands(
    [band(at('13:00'), at('13:10'))],
    [{ startMs: at('13:04'), endMs: at('13:05') }],
  );
  expect(parts.map((part) => [part.startMs, part.endMs])).toEqual([
    [at('13:00'), at('13:04')],
    [at('13:05'), at('13:10')],
  ]);
  // The words once, on the larger part.
  expect(parts.map((part) => part.label)).toEqual(['', 'Lost power']);

  draw([band(at('13:00'), at('13:10'))], [{ startMs: at('13:04'), endMs: at('13:05') }]);
  expect(screen.getAllByTestId('offline-band')).toHaveLength(2);
  expect(screen.getAllByTestId('offline-band-label')).toHaveLength(1);
});

test('a band with footage all through it is not drawn', () => {
  expect(
    clipBands([band(at('13:00'), at('13:10'))], [{ startMs: at('12:00'), endMs: at('14:00') }]),
  ).toEqual([]);
});

test('the label appears once per band', () => {
  draw([band(at('12:00'), at('14:00'))]);
  expect(screen.getAllByTestId('offline-band')).toHaveLength(1);
  expect(screen.getAllByTestId('offline-band-label')).toHaveLength(1);
});

test('a band on its side runs along the scale from its now end', () => {
  render(
    <OfflineBands
      bands={[band(at('13:02'), at('13:08'))]}
      footage={[]}
      view={VIEW}
      height={HEIGHT}
      inset={INSET}
      horizontal
    />,
  );
  const drawn = screen.getByTestId('offline-band');
  expect(drawn.style.right).toBe('152px');
  expect(drawn.style.width).toBe('120px');
  expect(drawn).toHaveAttribute('data-horizontal');
});

const json = (body: unknown) =>
  new Response(JSON.stringify(body), {
    status: 200,
    headers: { 'content-type': 'application/json' },
  });

function system(id: string, kind: string, cameraId: string | null, reason?: string): BoxEventModel {
  return {
    id,
    source: 'system',
    kind,
    cameraId,
    severity: 'error',
    start: new Date(NOW - 60 * MINUTE).toISOString(),
    end: new Date(NOW - 50 * MINUTE).toISOString(),
    message: kind,
    ...(reason === undefined ? {} : { reason }),
  };
}

/** A box that answers every listing of events with an outage and a disconnect of Gate. */
function boxWithBoth() {
  const asked: string[] = [];
  const fetch: Fetch = (input) => {
    asked.push(input);
    return Promise.resolve(
      json({
        items: [
          system('outage', 'bullseye_offline', null, 'lost_power'),
          system('gone', 'camera_offline', 'gate'),
        ],
      }),
    );
  };
  const sockets = fakeSockets();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  return { asked, wrapper };
}

test('a camera disconnect shows only on its camera', async () => {
  const { asked, wrapper } = boxWithBoth();
  const grid = renderHook(() => useOfflineBands(null, NOW - 30 * MINUTE, NOW), { wrapper });
  await waitFor(() => {
    expect(grid.result.current).toHaveLength(1);
  });
  expect(grid.result.current[0]).toMatchObject({ kind: 'bullseye', label: 'Lost power' });
  expect(asked.some((url) => url.includes('camera_offline'))).toBe(false);

  const gate = renderHook(() => useOfflineBands('gate', NOW - 30 * MINUTE, NOW), { wrapper });
  await waitFor(() => {
    expect(gate.result.current).toHaveLength(2);
  });
  expect(gate.result.current.find((one) => one.kind === 'camera')?.label).toBe(
    'Camera disconnected',
  );
});
