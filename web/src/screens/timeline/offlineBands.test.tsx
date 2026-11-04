import { render, renderHook, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { positionOf, spanOf, type ScaleView } from '../timeScale';
import {
  BAND_LABEL_PX,
  clearOf,
  gapBetween,
  layoutBands,
  OfflineBands,
  PLAYHEAD_PILL_HALF_PX,
  TIME_LABEL_HALF_PX,
} from './OfflineBands';
import { mergeGaps } from './gapBands';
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
  detail: label,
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

test('the label is centred in the visible part of a band', () => {
  // Above the view and into it: centred in the part from the view's top to the band's end.
  expect(labelTop(-500, 300, 0, 800, 20)).toBe(140);
  // Only its last 120 px are on screen: centred in them.
  expect(labelTop(-500, 120, 0, 800, 20)).toBe(50);
  // All of it on screen: centred in the band.
  expect(labelTop(200, 400, 0, 800, 20)).toBe(290);
  // Past the view's foot as well: centred in the part on screen.
  expect(labelTop(600, 1200, 0, 800, 20)).toBe(690);
  // A visible part shorter than the words: at its start.
  expect(labelTop(790, 900, 0, 800, 20)).toBe(790);
});

test('the label of a band wholly in view is centred in it', () => {
  draw([band(at('12:00'), at('13:10'))]);
  // From 13:10 (100 px) down to the view's foot (600 px): the words' middle at 350 px.
  const top = positionOf(at('13:10'), VIEW, HEIGHT) + INSET;
  expect(screen.getByTestId('offline-band').style.top).toBe(`${String(top)}px`);
  expect(screen.getByTestId('offline-band-label').style.top).toBe(
    `${String(350 - BAND_LABEL_PX / 2 + INSET)}px`,
  );
});

test('a band reaching past both ends of the view has its words in the middle of the view', () => {
  draw([band(at('12:00'), at('13:30'))]);
  const drawn = screen.getByTestId('offline-band');
  expect(drawn.style.top).toBe(`${String(INSET)}px`);
  expect(drawn.style.height).toBe(`${String(HEIGHT)}px`);
  expect(screen.getByTestId('offline-band-label').style.top).toBe(
    `${String(HEIGHT / 2 - BAND_LABEL_PX / 2 + INSET)}px`,
  );
});

test('the label keeps out of the gap chip and the chip of the label', () => {
  // The band from 13:15 (the top) down to 12:50 (500 px): centred, the words would start at 242;
  // the playhead at 240 with its chip below takes 228 to 304, so they move the least way: up.
  render(
    <OfflineBands
      bands={[band(at('12:50'), at('13:20'))]}
      footage={[]}
      view={VIEW}
      height={HEIGHT}
      inset={INSET}
      horizontal={false}
      side="scale"
      chip={{ atPx: 240, flip: false }}
    />,
  );
  expect(screen.getByTestId('offline-band-label').style.top).toBe(
    `${String(240 - PLAYHEAD_PILL_HALF_PX - BAND_LABEL_PX + INSET)}px`,
  );
  // Just past the chip when that is the nearer side, or the only one that fits.
  expect(clearOf(60, 16, 0, 300, { from: 0, to: 64 })).toBe(64);
  expect(clearOf(250, 16, 0, 300, { from: 240, to: 300 })).toBe(224);
  expect(clearOf(0, 16, 0, 40, { from: 0, to: 64 })).toBeNull();
  expect(clearOf(100, 16, 0, 300, { from: 0, to: 64 })).toBe(100);
});

test('a band is drawn only where the coverage was read', () => {
  // Coverage read from 13:00 only: footage before it is unknown, so the band stops there.
  const layout = layoutBands(
    [band(at('12:40'), at('13:10'))],
    [],
    { fromMs: at('13:00'), toMs: at('13:15') },
    VIEW,
    HEIGHT,
  );
  expect(layout).toHaveLength(1);
  expect(layout[0]?.top).toBe(positionOf(at('13:10'), VIEW, HEIGHT));
  expect(layout[0]?.size).toBe(
    positionOf(at('13:00'), VIEW, HEIGHT) - positionOf(at('13:10'), VIEW, HEIGHT),
  );
});

test('the words lie on the pictures side of the coverage line while pictures are open', () => {
  draw([band(at('13:02'), at('13:08'))]);
  expect(screen.getByTestId('offline-band-label')).toHaveAttribute('data-side', 'pictures');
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
  // Its words are centred along the band's part on screen, by a box that spans exactly that part.
  const track = screen.getByTestId('offline-band-label').parentElement;
  expect(track?.style.right).toBe('152px');
  expect(track?.style.width).toBe('120px');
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

test('a camera disconnect shows only on its camera, and over an outage it is one gap', async () => {
  const { asked, wrapper } = boxWithBoth();
  const grid = renderHook(() => useOfflineBands(null, NOW - 30 * MINUTE, NOW), { wrapper });
  await waitFor(() => {
    expect(grid.result.current).toHaveLength(1);
  });
  expect(grid.result.current[0]).toMatchObject({ kind: 'bullseye', label: 'Lost power' });
  expect(asked.some((url) => url.includes('camera_offline'))).toBe(false);

  // On Gate's own timeline the disconnect and the outage over the same stretch are one gap with
  // one label, the disconnect's, which covers it, and both in its details.
  const gate = renderHook(() => useOfflineBands('gate', NOW - 30 * MINUTE, NOW), { wrapper });
  await waitFor(() => {
    expect(gate.result.current[0]?.details).toHaveLength(2);
  });
  expect(gate.result.current).toHaveLength(1);
  expect(gate.result.current[0]).toMatchObject({ kind: 'camera', label: 'Camera disconnected' });
  expect(gate.result.current[0]?.details?.map((one) => one.words).sort()).toEqual([
    'Camera disconnected',
    'Lost power',
  ]);
});

test('an outage begun days before the view still covers it and is asked for with no start', async () => {
  const asked: string[] = [];
  const DAY = 24 * 60 * MINUTE;
  const fetch: Fetch = (input) => {
    asked.push(input);
    return Promise.resolve(
      json({
        items: [
          {
            ...system('weekend', 'bullseye_offline', null, 'lost_power'),
            start: new Date(NOW - 3 * DAY).toISOString(),
            end: new Date(NOW - 5 * MINUTE).toISOString(),
          },
          {
            ...system('long-ago', 'bullseye_offline', null, 'stopped'),
            start: new Date(NOW - 4 * DAY).toISOString(),
            end: new Date(NOW - 3.5 * DAY).toISOString(),
          },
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
  const grid = renderHook(() => useOfflineBands(null, NOW - 30 * MINUTE, NOW), { wrapper });
  await waitFor(() => {
    expect(grid.result.current).toHaveLength(1);
  });
  expect(grid.result.current[0]).toMatchObject({
    id: 'weekend',
    startMs: NOW - 3 * DAY,
    endMs: NOW - 5 * MINUTE,
  });
  const listing = asked.find((url) => url.includes('bullseye_offline')) ?? '';
  expect(listing).not.toMatch(/[?&]from=/);
  expect(listing).toMatch(/[?&]to=/);
});

test('on the scale side the label moves to the nearest gap between time labels', () => {
  // Time labels every 40 px from 20 (each 8 px either side): gaps of 24 px, e.g. 268 to 292.
  const ticks = [20, 60, 100, 140, 180, 220, 260, 300, 340, 380, 420, 460, 500, 540, 580];
  // Centred, the words would start at 292 - 8 = 284 (over the label at 300); the nearest gap
  // with room is 268 to 292, so they start at 276 (their own box 276 to 292).
  expect(gapBetween(284, 16, 0, 600, ticks, null)).toBe(276);
  // Wherever they land, their box overlaps no time label.
  for (const at of [0, 37, 150, 284, 410, 583]) {
    const place = gapBetween(at, 16, 0, 600, ticks, null);
    expect(place).not.toBeNull();
    const top = place ?? 0;
    for (const y of ticks) {
      expect(top + 16 <= y - TIME_LABEL_HALF_PX || top >= y + TIME_LABEL_HALF_PX).toBe(true);
    }
  }
  // No gap with room (labels 16 px apart): none, and the centre is kept.
  expect(gapBetween(50, 16, 0, 100, [10, 26, 42, 58, 74, 90], null)).toBeNull();
  // The gap the chip takes is skipped: the nearest other one, below it.
  expect(gapBetween(284, 16, 0, 600, ticks, { from: 260, to: 300 })).toBe(308);

  // Drawn on the scale's side: the words of a band centred over a time label move into a gap.
  render(
    <OfflineBands
      bands={[band(at('12:00'), at('13:30'))]}
      footage={[]}
      view={VIEW}
      height={HEIGHT}
      inset={INSET}
      horizontal={false}
      side="scale"
      timeLabels={[300]}
    />,
  );
  // Centred they would start at 292 (over 292 to 308); the nearest gap is above the label.
  expect(screen.getByTestId('offline-band-label').style.top).toBe(
    `${String(300 - TIME_LABEL_HALF_PX - BAND_LABEL_PX + INSET)}px`,
  );
});

/** A band's words beside the pictures, with the pictures (their spans down the view) open. */
function drawBeside(bands: OfflineBand[], pictures: { from: number; to: number }[]) {
  return render(
    <OfflineBands
      bands={bands}
      footage={[]}
      view={VIEW}
      height={HEIGHT}
      inset={INSET}
      horizontal={false}
      side="pictures"
      pictures={pictures}
    />,
  );
}

test('beside the pictures the words keep out of every picture, moving the least way inside the band', () => {
  // 13:05 (200 px) down to 12:55 (400 px): centred, the words start at 292, on a picture from 250
  // to 330. Past it (330) is nearer than before it (234), and both are inside the band.
  drawBeside([band(at('12:55'), at('13:05'), 'Stopped')], [{ from: 250, to: 330 }]);
  const words = screen.getByTestId('offline-band-label');
  expect(words).toHaveAttribute('data-side', 'pictures');
  expect(words.style.top).toBe(`${String(330 + INSET)}px`);
});

test('words that cannot clear the pictures inside the band go to the scale’s side, never over a picture', () => {
  // The band's whole part on screen lies beside two pictures with a gap's room between them only.
  drawBeside(
    [band(at('12:55'), at('13:05'), 'Stopped')],
    [
      { from: 150, to: 300 },
      { from: 304, to: 450 },
    ],
  );
  expect(screen.getByTestId('offline-band-label')).toHaveAttribute('data-side', 'scale');
});

test('a thin row beside a picture has its words on the scale’s side, and away from one on the pictures’ side', () => {
  // Twelve seconds before 13:05 (200 px): a 4 px row beside a picture from 170 to 230.
  const { unmount } = drawBeside(
    [band(at('13:05') - 12_000, at('13:05'), 'Stopped')],
    [{ from: 170, to: 230 }],
  );
  expect(screen.getByTestId('offline-band-label')).toHaveAttribute('data-side', 'scale');
  unmount();
  drawBeside([band(at('13:05') - 12_000, at('13:05'), 'Stopped')], [{ from: 300, to: 360 }]);
  expect(screen.getByTestId('offline-band-label')).toHaveAttribute('data-side', 'pictures');
});

test("a gap of overlapping causes shows one label, which opens what happened in it (the owner's case)", async () => {
  // The camera away 12:50–13:10, the server restarted twice inside it.
  const restart = (id: string, from: string, to: string): OfflineBand => ({
    id,
    startMs: at(from),
    endMs: at(to),
    label: 'Server restarting',
    kind: 'bullseye',
    detail: 'Server restarted',
  });
  const away: OfflineBand = {
    id: 'away',
    startMs: at('12:50'),
    endMs: at('13:10'),
    label: 'Camera disconnected',
    kind: 'camera',
    detail: 'Camera disconnected',
  };
  render(
    <OfflineBands
      bands={mergeGaps([restart('r1', '12:55', '12:56'), away, restart('r2', '13:00', '13:01')])}
      footage={[]}
      view={VIEW}
      height={HEIGHT}
      inset={INSET}
      horizontal={false}
      timeWords={(ms) => new Date(ms).toISOString().slice(11, 16)}
    />,
  );
  // One label, never stacked.
  expect(screen.getAllByTestId('offline-band-label')).toHaveLength(1);
  const words = screen.getByRole('button', { name: 'Camera disconnected. What happened' });
  expect(words).toHaveTextContent('Camera disconnected');
  await userEvent.click(words);
  expect(words).toHaveAccessibleDescription(
    '12:50–13:10 Camera disconnected · 12:55–12:56 Server restarted · 13:00–13:01 Server restarted',
  );
});
