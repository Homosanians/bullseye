import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { DeviceStream } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { forgetRecordedChoices } from '../recordedQuality';
import { ANNOUNCE_DEBOUNCE_MS } from '../ZoomControl';
import { ClipPlayer } from './QuickPlayer';

/*
 * The digital zoom of the event player: the one-camera view's (useStageZoom, ZoomStore, ZoomBadge),
 * on the player's picture. jsdom lays nothing out, so every element is given an 800 × 450 box.
 */

const FROM = Date.parse('2026-10-24T11:00:00Z');
const TO = FROM + 60_000;
const BOX = { width: 800, height: 450 };
const iso = (ms: number) => new Date(ms).toISOString();

const STREAMS: DeviceStream[] = (['main', 'sub'] as const).map((role) => ({
  role,
  state: 'receiving',
  codec: 'avc1.64001F',
  width: role === 'main' ? 1920 : 640,
  height: role === 'main' ? 1080 : 360,
  frameRate: role === 'main' ? 20 : 10,
  gopSeconds: 2,
  bitrateKbps: role === 'main' ? 4000 : 500,
}));

let seek: MockInstance<RecordedPlayer['seek']>;
let previewSeek: MockInstance<RecordedPlayer['previewSeek']>;

beforeEach(() => {
  forgetRecordedChoices();
  // The level is told once a frame in real life; here at once.
  vi.stubGlobal('requestAnimationFrame', (run: FrameRequestCallback) => {
    run(0);
    return 0;
  });
  // A stepped-to item's picture is a new element: every element has the box, not one.
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue(
    new DOMRect(0, 0, BOX.width, BOX.height),
  );
  seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function api() {
  const box = createMockControlPlane(FROM, {});
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'http://box');
    if (url.pathname.endsWith('/coverage')) {
      const whole = [{ start: iso(FROM - 60_000), end: iso(TO + 60_000) }];
      return new Response(
        JSON.stringify({
          streams: [
            { role: 'main', ranges: whole },
            { role: 'sub', ranges: whole },
          ],
          drops: [],
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } },
      );
    }
    return box.fetch(input, init);
  };
  return createApiClient({ fetch });
}

function player(playerKey: string, cameraId: string, title: string) {
  return (
    <ClipPlayer
      playerKey={playerKey}
      title={title}
      cameraId={cameraId}
      streams={STREAMS}
      window={{ fromMs: FROM, toMs: TO, span: null }}
      access="play"
      tooLongWords="Too long."
      neighbours={{ noun: 'event', onPrevious: null, onNext: null }}
      onClose={() => undefined}
      frame="pane"
    />
  );
}

async function renderPlayer() {
  const client = api();
  const wrap = (node: React.ReactNode) => (
    <ApiContext value={client}>
      <AsAdmin>{node}</AsAdmin>
    </ApiContext>
  );
  const view = render(wrap(player('one', 'gate', 'Gate')));
  await settle();
  return {
    ...view,
    /** Another item in the same frame (the player of the item is made anew, the frame stays). */
    step: async (playerKey: string, cameraId: string, title: string) => {
      view.rerender(wrap(player(playerKey, cameraId, title)));
      await settle();
    },
  };
}

/** The effects of a new picture (its zoom's listeners) run a moment after the commit. */
async function settle() {
  await act(async () => {
    await Promise.resolve();
  });
}

const region = () => screen.getByRole('group', { name: /^Picture of / });
const layer = () => region().firstElementChild as HTMLElement;
const scaleOf = () => Number(/scale\(([\d.]+)\)/.exec(layer().style.transform)?.[1] ?? 1);
const badge = () => screen.queryByTestId('zoom-badge');

const wheelIn = (clientX = 400, clientY = 225) => {
  fireEvent.wheel(region(), { deltaY: -500, clientX, clientY });
};

test('a wheel over the picture zooms it at the pointer, and the badge shows the level', async () => {
  await renderPlayer();
  expect(region()).toHaveAttribute('tabindex', '0');
  expect(badge()).toBeNull();
  wheelIn(200, 100);
  expect(scaleOf()).toBeGreaterThan(1);
  expect(region()).toHaveAttribute('data-zoomed');
  expect(badge()).not.toBeNull();
  // The point under the pointer stays where it was: the picture moved left and up.
  expect(layer().style.transform).toMatch(/translate\(-[\d.]+px, -[\d.]+px\)/);
});

test('the zoom stays when stepping to another item of the same camera, and is 1× for another camera', async () => {
  const { step } = await renderPlayer();
  wheelIn();
  const zoomed = layer().style.transform;
  expect(scaleOf()).toBeGreaterThan(1);

  await step('two', 'gate', 'Gate');
  expect(layer().style.transform).toBe(zoomed);
  expect(badge()).not.toBeNull();

  await step('three', 'door', 'Door');
  expect(scaleOf()).toBe(1);
  expect(badge()).toBeNull();

  // Back on the first camera: a camera between them started it again at 1×.
  await step('four', 'gate', 'Gate');
  expect(scaleOf()).toBe(1);
});

test('a drag of the zoomed picture pans it, and never seeks or previews', async () => {
  await renderPlayer();
  await waitFor(() => {
    expect(seek).toHaveBeenCalled();
  });
  wheelIn();
  const seeks = seek.mock.calls.length;
  const previews = previewSeek.mock.calls.length;
  const before = layer().style.transform;

  fireEvent.pointerDown(region(), {
    pointerId: 1,
    pointerType: 'mouse',
    button: 0,
    clientX: 400,
    clientY: 225,
  });
  fireEvent.pointerMove(region(), {
    pointerId: 1,
    pointerType: 'mouse',
    clientX: 460,
    clientY: 255,
  });
  fireEvent.pointerUp(region(), { pointerId: 1, pointerType: 'mouse', clientX: 460, clientY: 255 });
  fireEvent.click(region(), { clientX: 460, clientY: 255 });

  expect(layer().style.transform).not.toBe(before);
  expect(seek.mock.calls.length).toBe(seeks);
  expect(previewSeek.mock.calls.length).toBe(previews);
});

test('a double-click puts the zoomed picture back to 1×, and the badge resets it too', async () => {
  await renderPlayer();
  wheelIn();
  fireEvent.dblClick(region(), { clientX: 400, clientY: 225 });
  expect(scaleOf()).toBe(1);
  expect(badge()).toBeNull();

  wheelIn();
  fireEvent.click(screen.getByRole('button', { name: 'Reset zoom of Gate' }));
  expect(scaleOf()).toBe(1);
  // The focus goes back to the picture, not to the page.
  expect(region()).toHaveFocus();
});

test("the one-camera view's keys zoom the focused picture, and the level is said as live says it", async () => {
  await renderPlayer();
  region().focus();
  fireEvent.keyDown(region(), { key: '+' });
  expect(scaleOf()).toBe(1.25);
  await waitFor(
    () => {
      expect(screen.getByText('Gate: zoom 1.3×.')).toBeInTheDocument();
    },
    { timeout: ANNOUNCE_DEBOUNCE_MS * 5 },
  );
  fireEvent.keyDown(region(), { key: 'ArrowRight' });
  expect(layer().style.transform).toMatch(/translate\(-/);
  fireEvent.keyDown(region(), { key: '0', code: 'Digit0' });
  expect(scaleOf()).toBe(1);
});

test('the zoom keys go by the keycap on any layout, and Insert on the number pad is no reset', async () => {
  await renderPlayer();
  region().focus();
  // German: "+" is on the BracketRight key, "-" on the Slash key.
  fireEvent.keyDown(region(), { key: '+', code: 'BracketRight' });
  expect(scaleOf()).toBe(1.25);
  fireEvent.keyDown(region(), { key: '-', code: 'Slash' });
  expect(scaleOf()).toBe(1);
  fireEvent.keyDown(region(), { key: '+', code: 'NumpadAdd' });
  expect(scaleOf()).toBe(1.25);
  // The number pad's 0 with Num Lock off.
  fireEvent.keyDown(region(), { key: 'Insert', code: 'Numpad0' });
  expect(scaleOf()).toBe(1.25);
  // French AZERTY: the 0 key types "à", which is no Latin character: its place counts.
  fireEvent.keyDown(region(), { key: 'à', code: 'Digit0' });
  expect(scaleOf()).toBe(1);
});
