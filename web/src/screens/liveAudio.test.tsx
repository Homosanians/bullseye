import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { FakeAudioSource } from '../audio/fakeAudioSource';
import { resetVolumeForTests } from '../audio/volume';
import { LiveSocketContext } from '../video/context';
import { SWITCH_START_MS } from '../video/livePlayer';
import { fakeSockets, initSegment, keyframe, type FakeSocket } from '../video/fakes';
import { LiveTile, soundSwitchAfter, type TileStage } from './LiveTile';

/*
 * The speaker on a live tile (Task 13, D6 and D13), on the mocked box: Gate's camera sends AAC on
 * both streams, Yard's G.711. The player's own hand-over with the sound is in
 * livePlayerAudio.test.ts; here it is the tile around it.
 */

const LIVE = 'ws://localhost:3000/api/v1/devices';
const INIT = { type: 'init', codec: 'avc1.64001E', width: 640, height: 360 };

class Source extends FakeAudioSource {
  static isTypeSupported = () => true;
}

beforeEach(() => {
  window.localStorage.clear();
  resetVolumeForTests();
  vi.stubGlobal('MediaSource', Source);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
});

function renderTile(stage?: TileStage, first = { id: 'gate', name: 'Gate' }) {
  const sockets = fakeSockets();
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  const tile = (deviceId: string, name: string) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <LiveTile
          deviceId={deviceId}
          name={name}
          stream="sub"
          sound
          stage={stage}
          onOpen={stage ? undefined : () => undefined}
        />
      </LiveSocketContext>
    </ApiContext>
  );
  const view = render(tile(first.id, first.name));
  const audioSockets = () => sockets.opened.filter((socket) => socket.url.includes('/audio'));
  const videoSocket = (url: string) =>
    waitFor(() => {
      const socket = sockets.opened.findLast((candidate) => candidate.url === url);
      if (!socket) throw new Error(`no socket to ${url}`);
      return socket;
    });
  return {
    sockets,
    audioSockets,
    videoSocket,
    showOther: (deviceId: string, name: string) => {
      view.rerender(tile(deviceId, name));
    },
  };
}

/** A connection of the tile, described with its time zero and its first picture. */
function play(socket: FakeSocket, startMs: number) {
  act(() => {
    socket.open();
    socket.text({ ...INIT, startMs });
    socket.binary(initSegment());
    socket.binary(keyframe());
  });
}

function frontVideo(figure: HTMLElement) {
  return figure.querySelector<HTMLVideoElement>('video[data-front]');
}

test('a muted tile opens no audio socket', async () => {
  const { audioSockets, videoSocket } = renderTile();
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);

  const speaker = await screen.findByRole('button', { name: 'Turn sound on' });
  expect(speaker).toBeEnabled();
  expect(audioSockets()).toEqual([]);
  const figure = screen.getByRole('figure', { name: 'Gate' });
  for (const video of figure.querySelectorAll('video')) expect(video.muted).toBe(true);
});

test('turning sound on opens one audio socket and the picture never blanks', async () => {
  const { audioSockets, videoSocket } = renderTile();
  const first = await videoSocket(`${LIVE}/gate/live/sub`);
  play(first, 1_000_000);
  const figure = screen.getByRole('figure', { name: 'Gate' });
  const shown = frontVideo(figure);
  expect(shown).not.toBeNull();

  await userEvent.click(await screen.findByRole('button', { name: 'Turn sound on' }));

  // A new pair of the same stream, handed over to: the picture on screen stays in front and its
  // stream stays open until the new one is lined up with it.
  const paired = await videoSocket(`${LIVE}/gate/live/sub?keyframe=1`);
  expect(first.closed).toBe(false);
  expect(frontVideo(figure)).toBe(shown);
  play(paired, 1_008_000);
  expect(frontVideo(figure)).not.toBeNull();
  expect(audioSockets().map((socket) => socket.url)).toEqual([
    `${LIVE}/gate/live/main/audio?codec=pass&from=1008000`,
  ]);
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
});

test('a switch that fails after sound set during a lead-in is the picture’s, not the sound’s', () => {
  const sound = `${LIVE}/gate/live/main/audio?codec=pass`;
  // During the sub→main lead-in `setAudio` begins no hand-over: nothing is the sound's, so a
  // failed switch to main says its note instead of muting the tile.
  expect(soundSwitchAfter(false, null, sound)).toBeNull();
  expect(soundSwitchAfter(false, 'off', sound)).toBeNull();
  // A hand-over begun is tracked; the same sound again leaves it tracked.
  expect(soundSwitchAfter(true, null, sound)).toBe(sound);
  expect(soundSwitchAfter(false, sound, sound)).toBe(sound);
  expect(soundSwitchAfter(true, sound, 'off')).toBe('off');
});

test('a hand-over to the sound that is only slow keeps the sound on', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const { videoSocket } = renderTile();
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);
  await userEvent.click(await screen.findByRole('button', { name: 'Turn sound on' }));
  const paired = await videoSocket(`${LIVE}/gate/live/sub?keyframe=1`);

  // The new pair says nothing for longer than a switch should take: the player calls it slow.
  await act(async () => {
    await vi.advanceTimersByTimeAsync(SWITCH_START_MS + 100);
  });

  expect(paired.closed).toBe(false);
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
  vi.useRealTimers();
});

test('a tile that shows another camera is muted again', async () => {
  const { audioSockets, videoSocket, showOther } = renderTile();
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);
  await userEvent.click(await screen.findByRole('button', { name: 'Turn sound on' }));
  play(await videoSocket(`${LIVE}/gate/live/sub?keyframe=1`), 1_008_000);
  expect(audioSockets()).toHaveLength(1);

  showOther('yard', 'Yard');

  const yard = await screen.findByRole('figure', { name: 'Yard' });
  play(await videoSocket(`${LIVE}/yard/live/sub?keyframe=1`), 1_010_000);
  await waitFor(() => {
    expect(within(yard).getByRole('button', { name: 'Turn sound on' })).toBeInTheDocument();
  });
  expect(within(yard).queryByRole('button', { name: 'Turn sound off' })).toBeNull();
  // The new camera's stream was made without the sound: no audio socket of Yard's.
  expect(audioSockets().map((socket) => socket.url)).toEqual([
    `${LIVE}/gate/live/main/audio?codec=pass&from=1008000`,
  ]);
  for (const video of yard.querySelectorAll('video')) expect(video.muted).toBe(true);
});

test("the one camera view's bar has the speaker where the mute was", async () => {
  const { videoSocket } = renderTile({ pause: { at: null, onChange: () => undefined } });
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);

  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  const speaker = await within(bar).findByRole('button', { name: 'Turn sound on' });
  // In the bar's own slot, after play/pause and before the end group, and nowhere else on the tile.
  const slot = speaker.closest('[data-slot="speaker"]');
  expect(slot?.parentElement).toBe(bar);
  const end = bar.lastElementChild;
  expect(end).not.toBe(slot);
  if (end === null || slot === null) throw new Error('no end group');
  expect(slot.compareDocumentPosition(end) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  const figure = screen.getByRole('figure', { name: 'Gate' });
  expect(within(figure).getAllByRole('button', { name: /^Turn sound/ })).toEqual([speaker]);
});

test('a camera without an audio input has no speaker', async () => {
  const { videoSocket } = renderTile(undefined, { id: 'hall', name: 'Hall' });
  play(await videoSocket(`${LIVE}/hall/live/sub`), 1_000_000);
  const figure = await screen.findByRole('figure', { name: 'Hall' });
  await waitFor(() => {
    expect(within(figure).getByText('Live')).toBeInTheDocument();
  });
  expect(within(figure).queryByRole('button', { name: /^Turn sound/ })).toBeNull();
});
