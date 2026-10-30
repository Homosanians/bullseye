import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { MeContext } from '../api/permissions';
import { PERMISSIONS, type Me } from '../api/types';
import { FakeAudioSource } from '../audio/fakeAudioSource';
import { fakeTalk, installFakeMicrophone } from '../audio/talk/fakeMicrophone';
import { TalkContext } from '../audio/talk/talkSession';
import { resetVolumeForTests } from '../audio/volume';
import { ADMIN_ME } from '../test/asAdmin';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, initSegment, keyframe, type FakeSocket } from '../video/fakes';
import { LiveTile } from './LiveTile';

/*
 * "Hold to talk" in the one-camera view's bar (Task 19), on the mocked box: Gate takes the voice
 * over its ONVIF backchannel, Porch has sound but takes no voice.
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

function renderStage(deviceId: string, name: string, me: Me = ADMIN_ME) {
  const sockets = fakeSockets();
  const talk = fakeTalk();
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  render(
    <MeContext value={me}>
      <ApiContext value={api}>
        <LiveSocketContext value={sockets.create}>
          <TalkContext value={talk.deps}>
            <LiveTile
              deviceId={deviceId}
              name={name}
              stream="sub"
              sound
              stage={{ pause: { at: null, onChange: () => undefined } }}
            />
          </TalkContext>
        </LiveSocketContext>
      </ApiContext>
    </MeContext>,
  );
  const videoSocket = (url: string) =>
    waitFor(() => {
      const socket = sockets.opened.findLast((candidate) => candidate.url === url);
      if (!socket) throw new Error(`no socket to ${url}`);
      return socket;
    });
  return { videoSocket, talkSockets: talk.sockets };
}

function play(socket: FakeSocket, startMs: number) {
  act(() => {
    socket.open();
    socket.text({ ...INIT, startMs });
    socket.binary(initSegment());
    socket.binary(keyframe());
  });
}

test('the one camera view has "Hold to talk" right after the speaker', async () => {
  const { videoSocket } = renderStage('gate', 'Gate');
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);

  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  const talk = await within(bar).findByRole('button', { name: 'Hold to talk' });
  const speaker = within(bar).getByRole('button', { name: 'Turn sound on' });
  const slot = talk.closest('[data-slot="talk"]');
  expect(slot?.parentElement).toBe(bar);
  expect(speaker.closest('[data-slot="speaker"]')?.nextElementSibling).toBe(slot);
});

test('a camera that cannot play audio has no talk button', async () => {
  const { videoSocket } = renderStage('porch', 'Porch');
  play(await videoSocket(`${LIVE}/porch/live/sub`), 1_000_000);

  const bar = await screen.findByRole('toolbar', { name: 'Controls of Porch' });
  // Its sound is known (the speaker is there), and it takes no voice.
  await within(bar).findByRole('button', { name: /^Turn sound/ });
  expect(within(bar).queryByRole('button', { name: 'Hold to talk' })).toBeNull();
});

test('a user without talk has no talk button', async () => {
  const viewer: Me = {
    ...ADMIN_ME,
    isAdmin: false,
    level: 'custom',
    permissions: PERMISSIONS.filter((permission) => permission !== 'talk'),
  };
  const { videoSocket } = renderStage('gate', 'Gate', viewer);
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);

  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await within(bar).findByRole('button', { name: 'Turn sound on' });
  expect(within(bar).queryByRole('button', { name: 'Hold to talk' })).toBeNull();
});

test("holding to talk ducks the camera's sound in this tab, and the release brings it back", async () => {
  installFakeMicrophone();
  const { videoSocket, talkSockets } = renderStage('gate', 'Gate');
  play(await videoSocket(`${LIVE}/gate/live/sub`), 1_000_000);
  await userEvent.click(await screen.findByRole('button', { name: 'Turn sound on' }));
  play(await videoSocket(`${LIVE}/gate/live/sub?keyframe=1`), 1_008_000);
  const figure = screen.getByRole('figure', { name: 'Gate' });
  const front = () => figure.querySelector<HTMLVideoElement>('video[data-front]');
  await waitFor(() => {
    expect(front()?.muted).toBe(false);
  });

  const talk = screen.getByRole('button', { name: 'Hold to talk' });
  fireEvent.pointerDown(talk, { pointerId: 1, pointerType: 'mouse', button: 0 });
  await waitFor(() => {
    expect(talkSockets).toHaveLength(1);
  });

  expect(front()?.muted).toBe(true);
  // The tile keeps its turn: the speaker still says the sound is on.
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();

  fireEvent.pointerUp(talk, { pointerId: 1, pointerType: 'mouse' });
  expect(front()?.muted).toBe(false);
});
