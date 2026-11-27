import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { DeviceStream, EventHit, SegmentAudio, StreamRole } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { RecordedPlayer, type RecordedPlayerOptions } from '../../video/recordedPlayer';
import { FILL_WORDS } from '../holeFill';
import { forgetRecordedChoices, recordedChoice } from '../recordedQuality';
import { ClipPlayer, QuickPlayer, type PlayerNeighbours } from './QuickPlayer';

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

function renderPlayer(
  options: {
    downloadStream?: StreamRole;
    span?: boolean;
    frame?: 'dialog' | 'pane';
    neighbours?: PlayerNeighbours;
    /** The footage's segments over the window, each stream's with this sound. */
    sound?: { main: SegmentAudio | null; sub: SegmentAudio | null };
  } = {},
) {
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
    if (options.sound !== undefined && url.pathname.endsWith('/segments')) {
      // Minute files over the window; main keeps the camera's sound, sub as `sound.sub` says.
      const role = url.searchParams.get('stream');
      const items = [];
      for (let at = FROM - 120_000; at < TO + 60_000; at += 60_000) {
        items.push({
          start: iso(at),
          durationMs: 60_000,
          sizeBytes: 1000,
          open: false,
          audio: role === 'main' ? options.sound.main : options.sound.sub,
        });
      }
      return Response.json({ items, indexIncomplete: false });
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
  const tree = (playerKey: string, cameraId = 'gate') => (
    <ApiContext value={api}>
      <AsAdmin>
        <ClipPlayer
          playerKey={playerKey}
          title="Gate"
          cameraId={cameraId}
          streams={STREAMS}
          window={{
            fromMs: FROM,
            toMs: TO,
            span: options.span === true ? { startMs: FROM + 5000, endMs: FROM + 15_000 } : null,
          }}
          access="play"
          {...(options.downloadStream === undefined
            ? {}
            : { downloadStream: options.downloadStream })}
          tooLongWords="Too long."
          neighbours={options.neighbours ?? { noun: 'clip', onPrevious: null, onNext: null }}
          onClose={() => undefined}
          {...(options.frame === undefined ? {} : { frame: options.frame })}
        />
      </AsAdmin>
    </ApiContext>
  );
  const view = render(tree('one'));
  return {
    ...view,
    clips,
    covered,
    user: userEvent.setup(),
    /** Another item is played in the same frame (the Events pane's next event). */
    switchTo: (playerKey: string, cameraId?: string) => {
      view.rerender(tree(playerKey, cameraId));
    },
  };
}

/** The quality chip: one small button that shows the quality played and toggles it. */
const quality = () => screen.getByRole('button', { name: /^Picture quality/ });

/** The pointer moves onto 	arget, then the wheel turns there; false when the default was prevented. */
function wheelOver(target: Element, init: WheelEventInit): boolean {
  fireEvent.pointerMove(target);
  return fireEvent.wheel(target, init);
}

test('Auto plays high quality: HQ is chosen, from the window start, and the frame step is a main frame', async () => {
  renderPlayer();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(FROM);
  });
  expect(quality()).toHaveTextContent('HQ');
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
  expect(quality()).toHaveTextContent('HQ');

  await user.keyboard('{Shift>}{ArrowRight}{/Shift}');
  await waitFor(() => {
    expect(screen.queryByRole('img', { name: FILL_WORDS })).toBeNull();
  });
});

test('the viewer picks LQ: it is remembered for the camera, as the Playback bar does', async () => {
  const { user } = renderPlayer();
  await user.click(quality());
  expect(quality()).toHaveTextContent('LQ');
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

test('a window with a span draws it; there is no start button, and Home goes to the window start from anywhere in the player', async () => {
  const first = renderPlayer({ span: true });
  expect(document.querySelector('[class*="scrubEvent"]')).not.toBeNull();
  // A drag of the bar or Home does it.
  expect(screen.queryByRole('button', { name: /start/i })).toBeNull();
  first.unmount();

  const second = renderPlayer();
  expect(document.querySelector('[class*="scrubEvent"]')).toBeNull();
  await second.user.click(screen.getByRole('button', { name: 'Next frame' }));
  expect(seek).toHaveBeenLastCalledWith(FROM + 50);
  // The focus is on a button of the row, not on the bar: Home is still the player's.
  await second.user.keyboard('{Home}');
  expect(seek).toHaveBeenLastCalledWith(FROM);
});

/*
 * The controls: one playback row, play/pause, the
 * frames and the speed on the left, the sound and the quality on the right; the time beside the
 * bar; the items either side, the download and the timeline in the frame's header.
 */

/** The names of the buttons and links inside, in order. */
const names = (element: HTMLElement) =>
  [...element.querySelectorAll('button, a')].map(
    (each) => each.getAttribute('aria-label') ?? each.textContent,
  );
const playButton = () => screen.getByRole('button', { name: /^(Play|Pause)$/ });

test('the playback row: play, frame back, frame forward and the speed, then the quality; nothing else', async () => {
  renderPlayer();
  const bar = screen.getByRole('toolbar', { name: 'Player' });
  await waitFor(() => {
    expect(playButton()).toBeEnabled();
  });
  // The speaker sits before the quality where the footage has sound (its own test, below).
  expect(
    names(bar)
      .filter((name) => !name.startsWith('Turn sound'))
      .map((name) => (name === 'Play' ? 'Pause' : name)),
  ).toEqual([
    'Pause',
    'Previous frame',
    'Next frame',
    'Playback speed, 1×',
    'Picture quality HQ, switch to LQ',
  ]);
  expect(within(bar).getByRole('button', { name: 'Playback speed, 1×' })).toHaveTextContent('1×');
  expect(quality()).toHaveTextContent('HQ');
});

test('the speed is a compact "1×" button that opens a small list', async () => {
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const { user } = renderPlayer();
  const speed = screen.getByRole('button', { name: 'Playback speed, 1×' });

  await user.click(speed);
  const list = screen.getByRole('menu', { name: 'Playback speed' });
  await user.click(within(list).getByRole('menuitemradio', { name: '2×' }));

  expect(setRate).toHaveBeenLastCalledWith(2);
  expect(screen.getByRole('button', { name: 'Playback speed, 2×' })).toHaveTextContent('2×');
  expect(screen.queryByRole('menu', { name: 'Playback speed' })).toBeNull();
  window.localStorage.removeItem('bullseye.search.speed');
});

test('with a mouse, the wheel over the speed goes to the next speed up and the one before down, kept at the ends', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(pointer: fine)',
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  renderPlayer();
  const speed = () => screen.getByRole('button', { name: /^Playback speed, / });

  expect(wheelOver(speed(), { deltaY: -100 })).toBe(false);
  expect(speed()).toHaveTextContent('2×');
  expect(setRate).toHaveBeenLastCalledWith(2);
  wheelOver(speed(), { deltaY: -100 });
  wheelOver(speed(), { deltaY: -100 });
  expect(speed()).toHaveTextContent('4×');
  for (let i = 0; i < 4; i += 1) wheelOver(speed(), { deltaY: 100 });
  expect(speed()).toHaveTextContent('0.5×');
  // Said once, where the wheel stopped.
  expect(await screen.findByText('Speed 0.5×.')).toBeInTheDocument();
  window.localStorage.removeItem('bullseye.search.speed');
  vi.unstubAllGlobals();
});

test('the dialog: previous and next, the download and the timeline are in its title bar, before Close', async () => {
  const onPrevious = vi.fn();
  const onNext = vi.fn();
  renderPlayer({ neighbours: { noun: 'clip', onPrevious, onNext } });
  const dialog = screen.getByRole('dialog', { name: 'Gate' });
  const heading = within(dialog).getByRole('heading', { name: 'Gate' });
  const header = within(dialog).getByRole('group', { name: 'Clip actions' });
  // In the title bar, beside the title: not inside the heading that names the dialog.
  expect(heading.parentElement?.contains(header)).toBe(true);
  expect(heading.contains(header)).toBe(false);
  expect(names(header)).toEqual([
    'Previous clip',
    'Next clip',
    'Download clip',
    'Add to case',
    'Open in timeline',
  ]);
  const bar = screen.getByRole('toolbar', { name: 'Player' });
  for (const name of ['Previous clip', 'Next clip', 'Download clip', 'Open in timeline']) {
    expect(within(bar).queryByRole('button', { name })).toBeNull();
    expect(within(bar).queryByRole('link', { name })).toBeNull();
  }
  // The brackets still go either side, with the focus on a header button too.
  within(header).getByRole('button', { name: 'Download clip' }).focus();
  const user = userEvent.setup();
  await user.keyboard('[[');
  expect(onPrevious).toHaveBeenCalledTimes(1);
  await user.keyboard(']');
  expect(onNext).toHaveBeenCalledTimes(1);
});

test('the pane: the same actions in its header, beside its title', () => {
  renderPlayer({ frame: 'pane' });
  const pane = screen.getByRole('region', { name: 'Gate' });
  const heading = within(pane).getByRole('heading', { name: 'Gate' });
  const header = within(pane).getByRole('group', { name: 'Clip actions' });
  expect(heading.parentElement?.contains(header)).toBe(true);
  expect(names(header)).toEqual([
    'Previous clip',
    'Next clip',
    'Download clip',
    'Add to case',
    'Open in timeline',
  ]);
});

test('the time is beside the bar as elapsed / length, and the clock shows over the bar on a hover', async () => {
  const { user } = renderPlayer();
  const time = screen.getByText('0:00 / 1:00');
  const slider = screen.getByRole('slider', { name: 'Position in the clip' });
  expect(slider.parentElement).toBe(time.parentElement);
  // No clock line under the bar any more: the clock is the bar's hover tip, and the details'.
  expect(document.querySelector('time')).toBeNull();

  slider.focus();
  await user.keyboard('{Shift>}{ArrowRight}{/Shift}{ArrowRight}{ArrowRight}');
  expect(screen.getByText('0:12 / 1:00')).toBeInTheDocument();
  await user.keyboard('{End}');
  expect(screen.getByText('1:00 / 1:00')).toBeInTheDocument();

  vi.spyOn(slider, 'getBoundingClientRect').mockReturnValue(
    DOMRect.fromRect({ x: 0, y: 0, width: 600, height: 20 }),
  );
  fireEvent.pointerMove(slider, { pointerId: 1, pointerType: 'mouse', clientX: 300 });
  expect(slider.textContent).toMatch(/\d{1,2}:\d{2}:\d{2}/);
});

test('every button has a tooltip, with its key where it has one', () => {
  renderPlayer({ neighbours: { noun: 'clip', onPrevious: vi.fn(), onNext: vi.fn() } });
  const tip = (name: string) => {
    const element = screen.getByRole(name === 'Open in timeline' ? 'link' : 'button', { name });
    // A disabled button gets no hover: its tooltip is on its wrapper.
    return element.getAttribute('title') ?? element.parentElement?.getAttribute('title');
  };
  const play = playButton().getAttribute('aria-label') ?? '';
  expect(tip(play)).toBe(`${play} (Space)`);
  expect(tip('Previous frame')).toBe('Previous frame (,)');
  expect(tip('Next frame')).toBe('Next frame (.)');
  expect(tip('Playback speed, 1×')).toBe('Playback speed 1×');
  expect(tip('Picture quality HQ, switch to LQ')).toBe('High quality (main stream). Switch to LQ');
  expect(tip('Previous clip')).toBe('Previous clip ([)');
  expect(tip('Next clip')).toBe('Next clip (])');
  expect(tip('Download clip')).toBe('Download the clip as MP4');
  expect(tip('Open in timeline')).toBe('Open in the full timeline here');
});

test('Space plays and pauses with the focus on the bar', async () => {
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const { user } = renderPlayer();
  await waitFor(() => {
    expect(playButton()).toHaveAccessibleName('Pause');
  });
  screen.getByRole('slider', { name: 'Position in the clip' }).focus();
  await user.keyboard(' ');
  expect(pause).toHaveBeenCalledTimes(1);
});

test('touch screens: every control of the player is a --size-control square, which a coarse pointer makes 44 px', async () => {
  const { readFileSync } = await import('node:fs');
  const read = (path: string) => readFileSync(new URL(path, import.meta.url), 'utf8');
  const rule = /\n\.playerButton \{[^}]*\}/.exec(read('./search.module.css'))?.[0] ?? '';
  expect(rule).toMatch(/min-width: var\(--size-control\)/);
  expect(rule).toMatch(/height: var\(--size-control\)/);
  const coarse = /@media \(pointer: coarse\) \{\s*:root \{[^}]*\}/.exec(
    read('../../styles/tokens.css'),
  )?.[0];
  expect(coarse).toMatch(/--size-control: 44px/);
  // Every control of the row and the header wears it (the speaker is SpeakerButton's own square).
  renderPlayer();
  const controls = [
    ...screen.getByRole('toolbar', { name: 'Player' }).querySelectorAll('button'),
    ...screen.getByRole('group', { name: 'Clip actions' }).querySelectorAll('button, a'),
  ].filter((each) => !each.getAttribute('aria-label')?.startsWith('Turn sound'));
  expect(controls.length).toBe(10);
  for (const each of controls) expect(each.className).toMatch(/playerButton/);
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

const AAC: SegmentAudio = { codec: 'AAC', sampleRate: 16000, channels: 1, expired: false };

test('with the sound on, a click on the bar plays from there with the sound, never from the start', async () => {
  // Each player lists its own stream's footage (low quality without sound here, as a camera may
  // record it) and says what it shows: the speaker and the next player follow them.
  const calls: string[] = [];
  const shown = new WeakMap<object, number>();
  seek.mockImplementation(async function (this: RecordedPlayer, timeMs: number) {
    const options = (this as unknown as { options: RecordedPlayerOptions }).options;
    calls.push(`seek ${String((timeMs - FROM) / 1000)} ${options.audio ? 'sound' : 'muted'}`);
    await options.segments(timeMs - 60_000, timeMs + 60_000);
    shown.set(this, timeMs);
    options.onState('playing');
    options.onTime(timeMs);
  });
  previewSeek.mockImplementation(async function (this: RecordedPlayer, timeMs: number) {
    const options = (this as unknown as { options: RecordedPlayerOptions }).options;
    calls.push(`preview ${String((timeMs - FROM) / 1000)} ${options.audio ? 'sound' : 'muted'}`);
    await options.segments(timeMs - 60_000, timeMs + 60_000);
    shown.set(this, timeMs);
  });
  vi.spyOn(RecordedPlayer.prototype, 'pictureTimeMs', 'get').mockImplementation(function (
    this: RecordedPlayer,
  ) {
    return shown.get(this) ?? null;
  });
  vi.stubGlobal('MediaSource', { isTypeSupported: () => true });
  const { user } = renderPlayer({ sound: { main: AAC, sub: null } });
  const bar = screen.getByRole('toolbar', { name: 'Player' });
  await user.click(await within(bar).findByRole('button', { name: 'Turn sound on' }));
  await waitFor(() => {
    expect(calls.at(-1)).toBe('seek 0 sound');
  });
  await new Promise((resolve) => setTimeout(resolve, 50));
  vi.spyOn(slider(), 'getBoundingClientRect').mockReturnValue(
    DOMRect.fromRect({ x: 0, y: 0, width: WIDTH, height: 20 }),
  );
  const before = calls.length;
  press(FROM + 40_000);
  lift(FROM + 40_000);
  await new Promise((resolve) => setTimeout(resolve, 500));

  // The press shows the picture there (muted, a preview); the release plays it with the sound.
  expect(calls.slice(before)).toEqual(['preview 40 muted', 'seek 40 sound']);
  expect(within(bar).getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
});

test('the clip player whose sound cannot be had plays the picture on muted, its speaker unavailable', async () => {
  // The player gives up the run's sound (a picture that cannot play beside it, a box that cannot
  // give it): the speaker says so, and no player is made with the sound again.
  const sounds: unknown[] = [];
  seek.mockImplementation(async function (this: RecordedPlayer, timeMs: number) {
    const options = (this as unknown as { options: RecordedPlayerOptions }).options;
    sounds.push(options.audio ?? null);
    await options.segments(timeMs - 120_000, timeMs + 60_000);
    if (options.audio !== undefined) options.onAudioFailed?.('unsupported');
  });
  vi.spyOn(RecordedPlayer.prototype, 'pictureTimeMs', 'get').mockReturnValue(FROM - 80_000);
  vi.stubGlobal('MediaSource', { isTypeSupported: () => true });
  const { user } = renderPlayer();
  const bar = screen.getByRole('toolbar', { name: 'Player' });
  await user.click(await within(bar).findByRole('button', { name: 'Turn sound on' }));

  await waitFor(() => {
    expect(within(bar).getByRole('button', { name: 'Turn sound on' })).toBeDisabled();
  });
  expect(within(bar).getByRole('button', { name: 'Turn sound on' })).toHaveAccessibleDescription(
    'Sound unavailable in this browser',
  );
  const video = screen.getByLabelText('Recording of Gate');
  if (!(video instanceof HTMLVideoElement)) throw new Error('no video');
  expect(video.muted).toBe(true);
  await new Promise((resolve) => setTimeout(resolve, 50));
  // One player asked for the sound; none after the failure.
  expect(sounds.filter((sound) => sound !== null)).toHaveLength(1);
});

/*
 * No loading text, ever: while the box answers (another event, a moment
 * outside the buffer, a quality) the last frame stays and, past --motion-busy-delay, the shared
 * busy spinner shows over it, the picture aria-busy. The play button never waits: it always answers.
 */
interface StateOptions {
  onState: (state: 'idle' | 'loading' | 'playing' | 'paused' | 'caughtUp' | 'nothing') => void;
}
const stateOf = (index: number) =>
  (seek.mock.contexts[index] as { options: StateOptions }).options.onState;
/** --motion-busy-delay runs out: jsdom has no AnimationEvent, React hears the prefixed name. */
const delayEnds = (element: HTMLElement) => {
  act(() => {
    fireEvent(element, new Event('webkitAnimationEnd', { bubbles: true }));
  });
};
/** The wait's mark over the picture, while there is a wait. */
const busyMark = () => document.querySelector<HTMLElement>('[data-picture-busy]');
/** The picture's region: the one that is aria-busy. */
const pictureOf = () => busyMark()?.parentElement?.querySelector<HTMLElement>('[data-zoomable]');

test('the player never says Loading…: past the delay the spinner is over the picture, not before, until it plays', async () => {
  await playerUp();
  for (const state of ['idle', 'loading'] as const) {
    act(() => {
      stateOf(0)(state);
    });
    const mark = busyMark();
    expect(mark).not.toBeNull();
    expect(pictureOf()).not.toHaveAttribute('aria-busy');
    expect(mark?.querySelector('[data-spinner]')).toBeNull();
    delayEnds(mark as HTMLElement);
    expect(pictureOf()).toHaveAttribute('aria-busy', 'true');
    expect(busyMark()?.querySelector('[data-spinner]')).not.toBeNull();
    // Never on the play button: it keeps answering.
    expect(playButton()).not.toHaveAttribute('aria-busy');
    expect(screen.queryByText(/Loading|Waiting for footage/)).toBeNull();
    act(() => {
      stateOf(0)('playing');
    });
    expect(busyMark()).toBeNull();
    expect(document.querySelector('[data-spinner]')).toBeNull();
  }
  // Caught up with an event still going on: its picture is up, so no spinner and no line.
  act(() => {
    stateOf(0)('caughtUp');
  });
  expect(busyMark()).toBeNull();
  expect(screen.queryByText(/Waiting for footage/)).toBeNull();
  // A quick answer flickers nothing: the wait ended before the delay did.
  act(() => {
    stateOf(0)('loading');
  });
  act(() => {
    stateOf(0)('paused');
  });
  expect(busyMark()).toBeNull();
  // Not a wait: said as before.
  act(() => {
    stateOf(0)('nothing');
  });
  expect(screen.getByText('No footage at this time.')).toBeInTheDocument();
  expect(busyMark()).toBeNull();
});

test('a playback toggle always answers: Pause works while the box is still to answer', async () => {
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await playerUp();
  act(() => {
    stateOf(0)('loading');
  });
  delayEnds(busyMark() as HTMLElement);
  const play = playButton();
  expect(play).toBeEnabled();
  expect(play).not.toHaveAttribute('aria-busy');
  expect(play).toHaveAccessibleName('Pause');
  fireEvent.click(play);
  expect(pause).toHaveBeenCalledTimes(1);
});

test('another event keeps the last frame on screen until its own first picture', async () => {
  const draw = aPictureIsUp();
  const view = await playerUp();
  expect(held()).toBe(false);
  const calls = seek.mock.calls.length;
  view.switchTo('two');
  // The new item's picture is not up yet: the last frame of the one before is held over it.
  expect(held()).toBe(true);
  expect(draw).toHaveBeenCalled();
  await waitFor(() => {
    expect(seek.mock.calls.length).toBeGreaterThan(calls);
  });
  const next = (seek.mock.contexts.at(-1) as { options: RecordedPlayerOptions }).options;
  // The new player knows it is made over a held picture, and lets it go with its first one.
  expect(next.holdingPicture).toBe(true);
  expect(held()).toBe(true);
  act(() => {
    next.holdPicture?.(false);
  });
  expect(held()).toBe(false);
  expect(screen.queryByText(/Loading/)).toBeNull();
});

test('an item with no picture to show leaves none to the next: never a frame from two items back', async () => {
  aPictureIsUp();
  const view = await playerUp();
  view.switchTo('two');
  expect(held()).toBe(true);
  // The second has no footage: its hold goes, and its video never shows a picture.
  vi.spyOn(HTMLMediaElement.prototype, 'readyState', 'get').mockReturnValue(0);
  await waitFor(() => {
    expect(seek.mock.calls.length).toBeGreaterThan(1);
  });
  act(() => {
    stateOf(seek.mock.calls.length - 1)('nothing');
  });
  expect(held()).toBe(false);
  view.switchTo('three');
  expect(held()).toBe(false);
});

test("another camera's event drops the held frame, as Playback's hold does: never the last camera's picture", async () => {
  aPictureIsUp();
  const view = await playerUp();
  const calls = seek.mock.calls.length;
  view.switchTo('two', 'yard');
  expect(held()).toBe(false);
  await waitFor(() => {
    expect(seek.mock.calls.length).toBeGreaterThan(calls);
  });
  const next = (seek.mock.contexts.at(-1) as { options: RecordedPlayerOptions }).options;
  expect(next.holdingPicture).toBe(false);
  // Back on the first camera, the frame of the yard is not carried either.
  view.switchTo('three', 'gate');
  expect(held()).toBe(false);
});

/*
 * The clip's end (2026-11-27, the Events page: "0:23 / 0:12" while an event played). The player
 * plays the camera's recording, which goes on past the clip: the position is the clip's, never
 * past its length, and playback stops at the clip's end, as another recorder's event player does.
 */
interface TimeOptions {
  onTime: (timeMs: number) => void;
}
const timeOf = (index: number) =>
  (seek.mock.contexts[index] as { options: TimeOptions }).options.onTime;

test('the position beside the bar never runs past the length, however far the recording plays on', async () => {
  await playerUp();
  act(() => {
    stateOf(0)('playing');
    timeOf(0)(FROM + 59_400);
  });
  expect(screen.getByText('0:59 / 1:00')).toBeInTheDocument();
  act(() => {
    timeOf(0)(TO + 23_000);
  });
  expect(screen.getByText('1:00 / 1:00')).toBeInTheDocument();
  expect(screen.queryByText('1:23 / 1:00')).toBeNull();
  // The slider says the same: never a value past its maximum.
  expect(slider()).toHaveAttribute('aria-valuenow', String(TO));
});

test("playback stops at the clip's end: the picture pauses there", async () => {
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await playerUp();
  act(() => {
    stateOf(0)('playing');
    timeOf(0)(TO - 1000);
  });
  expect(pause).not.toHaveBeenCalled();
  act(() => {
    timeOf(0)(TO + 200);
  });
  expect(pause).toHaveBeenCalledTimes(1);
});

test("Play at the clip's end plays the clip again from its start, and the end's stop lets it play", async () => {
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await playerUp();
  act(() => {
    stateOf(0)('playing');
    timeOf(0)(TO + 200);
  });
  expect(pause).toHaveBeenCalledTimes(1);
  act(() => {
    stateOf(0)('paused');
  });
  const before = seek.mock.calls.length;
  fireEvent.click(playButton());
  expect(seek).toHaveBeenLastCalledWith(FROM);
  const run = seek.mock.calls.length - 1;
  expect(run).toBeGreaterThanOrEqual(before);
  // The new run plays before its first tick: nothing pauses it again at the old end.
  act(() => {
    stateOf(run)('playing');
  });
  expect(pause).toHaveBeenCalledTimes(1);
  act(() => {
    timeOf(run)(FROM);
  });
  expect(screen.getByText('0:00 / 1:00')).toBeInTheDocument();
  expect(pause).toHaveBeenCalledTimes(1);
});

test("a late time from the old end never pauses the replay; the clip's end still stops it after", async () => {
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await playerUp();
  act(() => {
    stateOf(0)('playing');
    timeOf(0)(TO + 200);
  });
  act(() => {
    stateOf(0)('paused');
  });
  fireEvent.click(playButton());
  const run = seek.mock.calls.length - 1;
  act(() => {
    stateOf(run)('playing');
  });
  // The old position's last timeupdate comes in after the replay was asked for.
  act(() => {
    timeOf(0)(TO + 300);
  });
  expect(pause).toHaveBeenCalledTimes(1);
  // The replay plays from its start; at the clip's end it stops again.
  act(() => {
    timeOf(run)(FROM + 1000);
  });
  expect(pause).toHaveBeenCalledTimes(1);
  act(() => {
    timeOf(run)(TO + 100);
  });
  expect(pause).toHaveBeenCalledTimes(2);
});

/*
 * The Events page's player of a result (`QuickPlayer`): a 2 s event that ended 5 s before it was
 * opened, with 5 s of pre-roll and 10 s of post-roll. Its clip runs to now (12 s) and grows each
 * second to its whole 17 s; once whole, the coverage is asked again for the part it grew by.
 */
const EVENT_END = FROM + 30_000;
const OPENED = EVENT_END + 5000;
const justEnded = {
  event: {
    id: 'car-1',
    source: 'bullseye',
    kind: 'vehicle',
    cameraId: 'gate',
    severity: 'info',
    start: iso(EVENT_END - 2000),
    end: iso(EVENT_END),
    message: '',
  },
  details: {},
  footage: 'kept',
  preRollMs: 5000,
  postRollMs: 10_000,
} as unknown as EventHit;

function renderQuickPlayer() {
  const box = createMockControlPlane(FROM, {});
  const asked: { to: number }[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'http://box');
    if (url.pathname.endsWith('/coverage')) {
      asked.push({ to: Date.parse(url.searchParams.get('to') ?? '') });
      // Footage only up to the moment the clip was opened: the camera dropped in the post-roll.
      return Response.json({
        streams: [
          { role: 'main', ranges: [{ start: iso(FROM - 60_000), end: iso(OPENED) }] },
          { role: 'sub', ranges: [{ start: iso(FROM - 60_000), end: iso(OPENED) }] },
        ],
        drops: [],
      });
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <QuickPlayer
          frame="pane"
          hit={justEnded}
          cameraName="Car park"
          tag={null}
          streams={STREAMS}
          onClose={() => undefined}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return asked;
}

/** Lets the requests and their answers through (setTimeout is never faked here). */
const settle = () =>
  act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 0));
  });

test("a just-ended event's clip grows each second to its pre-roll, event and post-roll", async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'], now: OPENED });
  try {
    renderQuickPlayer();
    await settle();
    expect(screen.getByText(/ 0:12$/)).toBeInTheDocument();
    act(() => {
      vi.advanceTimersByTime(6000);
    });
    expect(screen.getByText(/ 0:17$/)).toBeInTheDocument();
  } finally {
    vi.useRealTimers();
  }
});

test('once the clip is whole its coverage is asked again, so a gap in the part it grew by is drawn', async () => {
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'], now: OPENED });
  try {
    const asked = renderQuickPlayer();
    await settle();
    expect(asked.map((each) => each.to)).toEqual([OPENED]);
    act(() => {
      vi.advanceTimersByTime(6000);
    });
    await settle();
    expect(asked.map((each) => each.to)).toEqual([OPENED, EVENT_END + 10_000]);
  } finally {
    vi.useRealTimers();
  }
});
