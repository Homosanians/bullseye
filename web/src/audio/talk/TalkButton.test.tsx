import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { fakeTalk, installFakeMicrophone, type FakeTalkSocket } from './fakeMicrophone';
import {
  MIC_INSECURE,
  MIC_REFUSED,
  TALK_BUSY,
  TALK_SPEAKER_LOST,
  TALK_UNSUPPORTED,
  TalkButton,
} from './TalkButton';
import { MIC_CONSTRAINTS } from './micCapture';
import { TalkContext } from './talkSession';

/*
 * "Hold to talk" (Task 19, D15) over a fake microphone and a fake talk socket: the microphone
 * code (micCapture.ts) runs for real on top of them.
 */

const TALK = 'ws://localhost:3000/api/v1/devices/gate/talk';

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function renderButton(options: { announce?: (text: string) => void } = {}) {
  const talk = fakeTalk();
  const onTalking = vi.fn();
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  render(
    <ApiContext value={api}>
      <TalkContext value={talk.deps}>
        <TalkButton deviceId="gate" announce={options.announce} onTalking={onTalking} />
      </TalkContext>
    </ApiContext>,
  );
  const button = screen.getByRole('button', { name: 'Hold to talk' });
  const socket = () =>
    waitFor(() => {
      const opened = talk.sockets.at(-1);
      if (!opened) throw new Error('no talk socket');
      return opened;
    });
  return { button, sockets: talk.sockets, socket, onTalking };
}

/** Holds the button down and waits for the socket the microphone's answer opens. */
async function hold(button: HTMLElement, socket: () => Promise<FakeTalkSocket>) {
  fireEvent.pointerDown(button, { pointerId: 1, pointerType: 'mouse', button: 0 });
  const opened = await socket();
  act(() => {
    opened.open();
  });
  return opened;
}

test('holding the button opens the talk socket and sends 640 byte frames', async () => {
  const mic = installFakeMicrophone();
  const { button, socket } = renderButton();

  const opened = await hold(button, socket);
  act(() => {
    mic.speak();
    mic.speak();
  });

  expect(opened.url).toBe(TALK);
  expect(opened.binaryType).toBe('arraybuffer');
  expect(opened.sent[0]).toBe('{"sampleRate":16000}');
  const frames = opened.sent.slice(1);
  expect(frames).toHaveLength(2);
  for (const frame of frames) {
    expect(frame).toBeInstanceOf(ArrayBuffer);
    expect((frame as ArrayBuffer).byteLength).toBe(640);
  }
  // The voice cleaned up by the browser, so the camera's own sound is not sent back to it.
  expect(mic.getUserMedia).toHaveBeenCalledWith({ audio: MIC_CONSTRAINTS });
  expect(MIC_CONSTRAINTS).toMatchObject({
    echoCancellation: true,
    noiseSuppression: true,
    autoGainControl: true,
  });
  // Held, it shows so, with the level meter.
  expect(button).toHaveAttribute('data-held');
  expect(button).toHaveAccessibleDescription('Talking');
  expect(button).not.toHaveAttribute('aria-pressed');
  expect(button.querySelector('[data-meter]')).not.toBeNull();
});

test('releasing the button stops every microphone track', async () => {
  const mic = installFakeMicrophone();
  const { button, socket, onTalking } = renderButton();
  const opened = await hold(button, socket);
  expect(onTalking).toHaveBeenLastCalledWith(true);

  fireEvent.pointerUp(button, { pointerId: 1, pointerType: 'mouse' });

  for (const track of mic.tracks) expect(track.stop).toHaveBeenCalled();
  expect(opened.closedWith).toBe(1000);
  expect(mic.contexts.every((context) => context.state === 'closed')).toBe(true);
  expect(onTalking).toHaveBeenLastCalledWith(false);
  expect(button).not.toHaveAttribute('data-held');
  expect(button.querySelector('[data-meter]')).toBeNull();
  // Nothing more is sent after the release.
  const sent = opened.sent.length;
  act(() => {
    mic.speak();
  });
  expect(opened.sent).toHaveLength(sent);
});

test('the worklet reaches the speakers with one silent output, and the release takes it off', async () => {
  const mic = installFakeMicrophone();
  const { button, socket } = renderButton();
  await hold(button, socket);

  // Connected to the destination, or WebKit may never run it and no frame would go out.
  const node = mic.nodes[0];
  const context = mic.contexts[0];
  if (!node || !context) throw new Error('no audio graph');
  expect(node.options).toMatchObject({ numberOfOutputs: 1, outputChannelCount: [1] });
  expect(node.connect).toHaveBeenCalledWith(context.destination);
  expect(node.disconnect).not.toHaveBeenCalled();

  fireEvent.pointerUp(button, { pointerId: 1, pointerType: 'mouse' });

  expect(node.disconnect).toHaveBeenCalled();
  expect(context.state).toBe('closed');
});

test('losing focus mid-talk ends the talk', async () => {
  const mic = installFakeMicrophone();
  const { button, socket } = renderButton();
  const opened = await hold(button, socket);

  act(() => {
    window.dispatchEvent(new Event('blur'));
  });

  for (const track of mic.tracks) expect(track.stop).toHaveBeenCalled();
  expect(opened.closedWith).toBe(1000);
});

test('the page going out of sight mid-talk ends the talk', async () => {
  const mic = installFakeMicrophone();
  const { button, socket } = renderButton();
  const opened = await hold(button, socket);
  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');

  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });

  for (const track of mic.tracks) expect(track.stop).toHaveBeenCalled();
  expect(opened.closedWith).toBe(1000);
  visibility.mockRestore();
});

test('the space key held on the button talks until it is let go', async () => {
  const mic = installFakeMicrophone();
  const { button, socket } = renderButton();
  button.focus();

  fireEvent.keyDown(button, { key: ' ' });
  fireEvent.keyDown(button, { key: ' ', repeat: true });
  const opened = await socket();
  expect(mic.getUserMedia).toHaveBeenCalledTimes(1);
  fireEvent.keyUp(button, { key: ' ' });

  for (const track of mic.tracks) expect(track.stop).toHaveBeenCalled();
  expect(opened.closedWith).toBe(1000);
});

test('a release before the browser gives the microphone stops it as it comes and opens no socket', async () => {
  const mic = installFakeMicrophone({ hold: true });
  const { button, sockets } = renderButton();
  fireEvent.pointerDown(button, { pointerId: 1, pointerType: 'mouse', button: 0 });
  fireEvent.pointerUp(button, { pointerId: 1, pointerType: 'mouse' });

  await act(async () => {
    mic.answer();
    await Promise.resolve();
  });

  await waitFor(() => {
    for (const track of mic.tracks) expect(track.stop).toHaveBeenCalled();
  });
  expect(sockets).toEqual([]);
});

test('a refused microphone says so in words', async () => {
  installFakeMicrophone({ refuse: 'NotAllowedError' });
  const announce = vi.fn();
  const { button, sockets } = renderButton({ announce });

  fireEvent.pointerDown(button, { pointerId: 1, pointerType: 'mouse', button: 0 });

  expect(await screen.findByText(MIC_REFUSED)).toBeInTheDocument();
  expect(button).toHaveAttribute('title', MIC_REFUSED);
  expect(button).toHaveAccessibleDescription(MIC_REFUSED);
  expect(announce).toHaveBeenCalledWith(MIC_REFUSED);
  expect(button).not.toHaveAttribute('data-held');
  expect(sockets).toEqual([]);
});

test('a page off the secure address says talking needs it', async () => {
  installFakeMicrophone();
  vi.stubGlobal('isSecureContext', false);
  const { button, sockets } = renderButton();

  fireEvent.pointerDown(button, { pointerId: 1, pointerType: 'mouse', button: 0 });

  expect(await screen.findByText(MIC_INSECURE)).toBeInTheDocument();
  expect(sockets).toEqual([]);
});

test.each([
  [4009, TALK_BUSY],
  [4004, TALK_UNSUPPORTED],
  [4010, TALK_SPEAKER_LOST],
])('the box closing the talk with %i says so in words', async (code, words) => {
  const mic = installFakeMicrophone();
  const announce = vi.fn();
  const { button, socket } = renderButton({ announce });
  const opened = await hold(button, socket);

  act(() => {
    opened.serverCloses(code);
  });

  expect(await screen.findByText(words)).toBeInTheDocument();
  expect(button).toHaveAttribute('title', words);
  expect(announce).toHaveBeenCalledWith(words);
  for (const track of mic.tracks) expect(track.stop).toHaveBeenCalled();
  expect(button).not.toHaveAttribute('data-held');
});

test('a talk the box ends without words leaves no message, and the next press clears one', async () => {
  installFakeMicrophone();
  const { button, socket, sockets } = renderButton();
  const first = await hold(button, socket);
  act(() => {
    first.serverCloses(4009);
  });
  expect(await screen.findByText(TALK_BUSY)).toBeInTheDocument();

  fireEvent.pointerDown(button, { pointerId: 1, pointerType: 'mouse', button: 0 });
  const second = await waitFor(() => {
    const opened = sockets[1];
    if (!opened) throw new Error('no second socket');
    return opened;
  });
  expect(screen.queryByText(TALK_BUSY)).toBeNull();
  act(() => {
    second.open();
    second.serverCloses(1007);
  });
  expect(button).not.toHaveAttribute('data-held');
  expect(button).toHaveAttribute('title', 'Hold to talk');
});
