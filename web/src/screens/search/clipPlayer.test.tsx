import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { DeviceStream, StreamRole } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { RecordedPlayer, type RecordedPlayerOptions } from '../../video/recordedPlayer';
import { FILL_WORDS } from '../holeFill';
import { forgetRecordedChoices, recordedChoice } from '../recordedQuality';
import { ClipPlayer } from './QuickPlayer';

const FROM = Date.parse('2026-10-24T11:00:00Z');
const TO = FROM + 60_000;
/** Main has no footage from 20 s to 30 s into the window (a stall of the camera); sub is whole. */
const HOLE = { startMs: FROM + 20_000, endMs: FROM + 30_000 };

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
let stop: MockInstance<RecordedPlayer['stop']>;

beforeEach(() => {
  forgetRecordedChoices();
  seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  stop = vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function renderPlayer(options: { downloadStream?: StreamRole; span?: boolean } = {}) {
  const box = createMockControlPlane(FROM, {});
  const clips: URL[] = [];
  const covered = { asked: 0 };
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'http://box');
    if (url.pathname.endsWith('/coverage')) {
      covered.asked += 1;
      const coverage = {
        streams: [
          {
            role: 'main',
            ranges: [
              { start: iso(FROM - 60_000), end: iso(HOLE.startMs) },
              { start: iso(HOLE.endMs), end: iso(TO + 60_000) },
            ],
          },
          { role: 'sub', ranges: [{ start: iso(FROM - 60_000), end: iso(TO + 60_000) }] },
        ],
        drops: [],
      };
      return new Response(JSON.stringify(coverage), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    }
    if (url.pathname.endsWith('/clip')) {
      clips.push(url);
      return new Response(new Uint8Array([0, 0, 0, 8]), {
        status: 200,
        headers: { 'Content-Disposition': 'attachment; filename="gate.mp4"' },
      });
    }
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  const view = render(
    <ApiContext value={api}>
      <AsAdmin>
        <ClipPlayer
          playerKey="one"
          title="Gate"
          cameraId="gate"
          streams={STREAMS}
          window={{
            fromMs: FROM,
            toMs: TO,
            span: options.span === true ? { startMs: FROM + 5000, endMs: FROM + 15_000 } : null,
          }}
          access="play"
          startWords="Go to the clip's start"
          {...(options.downloadStream === undefined
            ? {}
            : { downloadStream: options.downloadStream })}
          tooLongWords="Too long."
          neighbours={{ noun: 'clip', onPrevious: null, onNext: null }}
          onClose={() => undefined}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { ...view, clips, covered, user: userEvent.setup() };
}

const quality = (name: string) =>
  within(screen.getByRole('radiogroup', { name: 'Picture quality' })).getByRole('radio', {
    name: name === 'HQ' ? 'High quality (main stream)' : 'Low quality (sub stream)',
  });

test('Auto plays high quality: HQ is chosen, from the window start, and the frame step is a main frame', async () => {
  renderPlayer();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(FROM);
  });
  expect(quality('HQ')).toBeChecked();
  expect(screen.queryByRole('img', { name: FILL_WORDS })).toBeNull();

  const user = userEvent.setup();
  await user.click(screen.getByRole('button', { name: 'Next frame' }));
  // Main is measured at 20 frames a second: one frame is 50 ms.
  expect(seek).toHaveBeenLastCalledWith(FROM + 50);
});

test('over a hole of high quality the low quality plays, marked on the picture', async () => {
  const { user, covered } = renderPlayer();
  const slider = screen.getByRole('slider', { name: 'Position in the clip' });
  // The coverage has come: the holes of main are known.
  await waitFor(() => {
    expect(covered.asked).toBe(1);
  });
  await new Promise((resolve) => setTimeout(resolve, 0));
  slider.focus();
  await user.keyboard('{Shift>}{ArrowRight}{ArrowRight}{/Shift}{ArrowRight}{ArrowRight}');

  expect(await screen.findByRole('img', { name: FILL_WORDS })).toBeInTheDocument();
  // The quality wanted stays HQ: it comes back where main has footage.
  expect(quality('HQ')).toBeChecked();

  await user.keyboard('{Shift>}{ArrowRight}{/Shift}');
  await waitFor(() => {
    expect(screen.queryByRole('img', { name: FILL_WORDS })).toBeNull();
  });
});

test('the viewer picks LQ: it is remembered for the camera, as the Playback bar does', async () => {
  const { user } = renderPlayer();
  await user.click(quality('LQ'));
  expect(quality('LQ')).toBeChecked();
  expect(recordedChoice('gate')).toBe('sub');
});

test('Download asks for the window with no stream, which the server answers with main where it has footage', async () => {
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { user, clips } = renderPlayer();

  await user.click(screen.getByRole('button', { name: 'Download clip' }));

  await waitFor(() => {
    expect(click).toHaveBeenCalled();
  });
  const url = clips.at(-1);
  expect(url?.pathname).toBe('/api/v1/devices/gate/clip');
  expect(url?.searchParams.get('stream')).toBeNull();
  expect(Date.parse(url?.searchParams.get('from') ?? '')).toBe(FROM);
  expect(Date.parse(url?.searchParams.get('to') ?? '')).toBe(TO);
});

test('a window with a span draws it, and the start button goes to the span; without one, to the window start', async () => {
  const first = renderPlayer({ span: true });
  expect(document.querySelector('[class*="scrubEvent"]')).not.toBeNull();
  await first.user.click(screen.getByRole('button', { name: "Go to the clip's start" }));
  expect(seek).toHaveBeenLastCalledWith(FROM + 5000);
  first.unmount();

  const second = renderPlayer();
  expect(document.querySelector('[class*="scrubEvent"]')).toBeNull();
  await second.user.click(screen.getByRole('button', { name: 'Next frame' }));
  await second.user.click(screen.getByRole('button', { name: "Go to the clip's start" }));
  expect(seek).toHaveBeenLastCalledWith(FROM);
});

/*
 * A fast drag of the handle never shows the picture's grey background (
 * "it may change video to gray background for a moment"). A drag plays the low quality stream
 * (a new player, a new source), a moment outside the buffer replaces the source, and the release
 * goes back to the quality wanted: each time the video has no picture until the new source's
 * first frame. The last frame is held on a canvas over it meanwhile (`usePictureHold`).
 */

/** A picture is decoded in the video, and a canvas can take a copy of it. */
function aPictureIsUp() {
  const draw = vi.fn();
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    drawImage: draw,
  } as never);
  vi.spyOn(HTMLMediaElement.prototype, 'readyState', 'get').mockReturnValue(4);
  vi.spyOn(HTMLVideoElement.prototype, 'videoWidth', 'get').mockReturnValue(640);
  vi.spyOn(HTMLVideoElement.prototype, 'videoHeight', 'get').mockReturnValue(360);
  return draw;
}

const WIDTH = 600;
const slider = () => screen.getByRole('slider', { name: 'Position in the clip' });
const xAt = (ms: number) => ((ms - FROM) / (TO - FROM)) * WIDTH;
const holdOf = () => document.querySelector('[data-testid="picture-hold"]');
const held = () => holdOf()?.hasAttribute('data-held') === true;

/** The player is up at the window's start, its coverage known, the bar measured. */
async function playerUp() {
  const view = renderPlayer();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(FROM);
  });
  await waitFor(() => {
    expect(view.covered.asked).toBe(1);
  });
  await new Promise((resolve) => setTimeout(resolve, 0));
  vi.spyOn(slider(), 'getBoundingClientRect').mockReturnValue(
    DOMRect.fromRect({ x: 0, y: 0, width: WIDTH, height: 20 }),
  );
  return view;
}

const press = (ms: number) => {
  fireEvent.pointerDown(slider(), {
    pointerId: 1,
    pointerType: 'mouse',
    button: 0,
    clientX: xAt(ms),
  });
};
const move = (ms: number) => {
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'mouse', clientX: xAt(ms) });
};
const lift = (ms: number) => {
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'mouse', clientX: xAt(ms) });
};

interface HeldOptions {
  holdPicture: (on: boolean) => void;
}
const optionsOf = (spy: MockInstance, index: number) =>
  (spy.mock.contexts[index] as { options: HeldOptions }).options;

test('a drag of the handle holds the last frame over the picture until the new source has one, the release too', async () => {
  const draw = aPictureIsUp();
  await playerUp();
  expect(holdOf()).not.toBeNull();
  expect(held()).toBe(false);

  // The drag plays the low quality stream: a new player, whose source has no frame yet.
  press(FROM + 30_000);
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalled();
  });
  expect(draw).toHaveBeenCalled();
  expect(held()).toBe(true);
  // The new source shows a frame: the copy goes (it fades out over it, CSS).
  act(() => {
    optionsOf(previewSeek, 0).holdPicture(false);
  });
  expect(held()).toBe(false);

  // The release plays the quality wanted again: another new player, the frame held again.
  lift(FROM + 30_000);
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(FROM + 30_000);
  });
  expect(held()).toBe(true);
  act(() => {
    optionsOf(seek, seek.mock.calls.length - 1).holdPicture(false);
  });
  expect(held()).toBe(false);
});

test('the frame is held before the old player lets go of its source, so no blank frame is painted between', async () => {
  aPictureIsUp();
  await playerUp();
  const order: string[] = [];
  stop.mockImplementation(() => {
    order.push(held() ? 'stopped while held' : 'stopped with nothing held');
  });

  press(FROM + 30_000);
  await waitFor(() => {
    expect(order.length).toBeGreaterThan(0);
  });
  lift(FROM + 40_000);
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(FROM + 40_000);
  });

  expect(order).toEqual(['stopped while held', 'stopped while held']);
});

test('the video itself is never hidden, faded or emptied by a drag: no class, style or source of it changes', async () => {
  aPictureIsUp();
  await playerUp();
  const video = screen.getByLabelText('Recording of Gate');
  const changes: string[] = [];
  const watch = new MutationObserver((records) => {
    for (const record of records) changes.push(record.attributeName ?? '');
  });
  watch.observe(video, { attributes: true });

  press(FROM + 10_000);
  for (let at = FROM + 10_000; at <= FROM + 50_000; at += 2_500) move(at);
  lift(FROM + 50_000);
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(FROM + 50_000);
  });
  await act(() => Promise.resolve());

  watch.disconnect();
  expect(changes.filter((name) => ['class', 'style', 'hidden', 'src'].includes(name))).toEqual([]);
});

test('a burst of drag moves runs one preview seek at a time and lands on the last; the release seeks exactly', async () => {
  aPictureIsUp();
  await playerUp();
  const asked: number[] = [];
  let inFlight = 0;
  let most = 0;
  const settles: (() => void)[] = [];
  previewSeek.mockImplementation((timeMs: number) => {
    asked.push(timeMs);
    inFlight += 1;
    most = Math.max(most, inFlight);
    return new Promise<void>((resolve) => {
      settles.push(() => {
        inFlight -= 1;
        resolve();
      });
    });
  });

  press(FROM + 5_000);
  for (let at = FROM + 6_000; at <= FROM + 45_000; at += 1_000) move(at);
  await waitFor(() => {
    expect(asked.length).toBe(1);
  });
  // Every move came while the first seek was out: only the newest waits.
  settles.shift()?.();
  await waitFor(() => {
    expect(asked.length).toBe(2);
  });
  settles.shift()?.();
  await new Promise((resolve) => setTimeout(resolve, 300));

  expect(most).toBe(1);
  expect(asked).toEqual([FROM + 5_000, FROM + 45_000]);

  lift(FROM + 45_500);
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(FROM + 45_500);
  });
});

test("the clip player has Playback's speaker: muted at first, and pressed it plays the recorded sound", async () => {
  // The seek lists the footage's segments, as the player does, and the picture stands in the
  // mocked Gate's last minute with sound (the box's now is the window's start), so the view
  // learns its sound.
  const sounds: unknown[] = [];
  seek.mockImplementation(async function (this: RecordedPlayer, timeMs: number) {
    const options = (this as unknown as { options: RecordedPlayerOptions }).options;
    sounds.push(options.audio ?? null);
    await options.segments(timeMs - 120_000, timeMs + 60_000);
  });
  vi.spyOn(RecordedPlayer.prototype, 'pictureTimeMs', 'get').mockReturnValue(FROM - 80_000);
  // A browser that plays the picture and its sound in one buffer.
  vi.stubGlobal('MediaSource', { isTypeSupported: () => true });
  const { user } = renderPlayer();
  const bar = screen.getByRole('toolbar', { name: 'Player' });
  // The mocked Gate keeps sound in its footage: the speaker comes once the listing says so.
  const speaker = await within(bar).findByRole('button', { name: 'Turn sound on' });
  expect(speaker).toBeEnabled();
  const video = screen.getByLabelText('Recording of Gate');
  if (!(video instanceof HTMLVideoElement)) throw new Error('no video');
  expect(video.muted).toBe(true);
  await user.click(speaker);
  expect(await within(bar).findByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
  await waitFor(() => {
    expect(video.muted).toBe(false);
  });
  // Muted, the player asked for no sound; with it on, a new player asks for the recorded audio.
  expect(sounds[0]).toBeNull();
  await waitFor(() => {
    expect(sounds.at(-1)).not.toBeNull();
  });
  await user.click(within(bar).getByRole('button', { name: 'Turn sound off' }));
  await waitFor(() => {
    expect(video.muted).toBe(true);
  });
});
