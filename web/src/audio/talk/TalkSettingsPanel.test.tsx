import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { installFakeMicrophone } from './fakeMicrophone';
import {
  KEPT_HERE,
  PLAY_PREVIEW,
  RESET_TALK,
  STOP_TEST,
  TEST_MIC,
  TEST_REFUSED,
  TalkSettingsPanel,
} from './TalkSettingsPanel';
import { TALK_DEFAULTS, resetTalkSettingsForTests, talkSettings } from './talkSettings';

/*
 * The talk settings panel over the fake microphone: the microphone code (micCapture.ts) runs for
 * real on top of it, and the settings are kept in this browser's storage.
 */

afterEach(() => {
  window.localStorage.clear();
  resetTalkSettingsForTests();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** Loudness to Manual: the boost and the compressor are shown. */
function chooseManual() {
  fireEvent.click(screen.getByRole('radio', { name: 'Manual' }));
}

const MICS = [
  { kind: 'audioinput', deviceId: 'default', label: 'Default' },
  { kind: 'audioinput', deviceId: 'usb', label: 'USB headset' },
  { kind: 'videoinput', deviceId: 'cam', label: 'Webcam' },
];

test('it says the settings are this browser’s, and a change is kept at once', () => {
  installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);

  expect(screen.getByText(KEPT_HERE)).toBeInTheDocument();
  fireEvent.click(screen.getByRole('switch', { name: 'Noise suppression' }));

  expect(talkSettings().noiseSuppression).toBe(false);
  expect(JSON.parse(window.localStorage.getItem('bullseye.talk.v1') ?? '{}')).toMatchObject({
    noiseSuppression: false,
  });
});

test('a test opens the chosen microphone with the browser processing as set', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  window.localStorage.setItem(
    'bullseye.talk.v1',
    JSON.stringify({ ...TALK_DEFAULTS, microphoneId: 'usb', echoCancellation: false }),
  );
  render(<TalkSettingsPanel />);

  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });

  expect(mic.getUserMedia.mock.calls[0]?.[0].audio).toMatchObject({
    deviceId: { exact: 'usb' },
    echoCancellation: false,
    noiseSuppression: true,
  });
  expect(mic.nodes[0]?.options).toMatchObject({ processorOptions: { voice: TALK_DEFAULTS.voice } });
  expect(screen.getByRole('button', { name: STOP_TEST })).toBeInTheDocument();
});

test('the meter shows the level going in and going out, and a shaping change is heard at once', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  chooseManual();
  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });

  act(() => {
    mic.speak(0.1, 0.01);
  });
  expect(screen.getByRole('meter', { name: 'Microphone level' })).toHaveAttribute(
    'aria-valuetext',
    '-40 dB',
  );
  expect(screen.getByRole('meter', { name: 'Sent level' })).toHaveAttribute(
    'aria-valuetext',
    '-20 dB',
  );

  fireEvent.change(screen.getByRole('slider', { name: /Boost/ }), { target: { value: '12' } });
  const posted = vi.mocked(mic.nodes[0]?.port.postMessage);
  expect(posted?.mock.lastCall?.[0]).toMatchObject({ voice: { boostDb: 12 } });
  // The same microphone stays open: only the shaping changed.
  expect(mic.getUserMedia).toHaveBeenCalledTimes(1);
});

test('another microphone during a test opens it again', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });

  fireEvent.click(screen.getByRole('switch', { name: 'Automatic gain' }));

  await waitFor(() => {
    expect(mic.getUserMedia).toHaveBeenCalledTimes(2);
  });
  expect(mic.tracks.every((track) => track.stop.mock.calls.length > 0)).toBe(true);
});

test('playback is offered once a test has recorded something; stopping the test stops the microphone', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  expect(screen.queryByRole('button', { name: PLAY_PREVIEW })).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });
  act(() => {
    mic.speak();
  });
  fireEvent.click(screen.getByRole('button', { name: STOP_TEST }));

  expect(screen.getByRole('button', { name: PLAY_PREVIEW })).toBeEnabled();
  expect(mic.tracks.every((track) => track.stop.mock.calls.length > 0)).toBe(true);
});

test('a refused microphone says so', async () => {
  installFakeMicrophone({ devices: MICS, refuse: 'NotAllowedError' });
  render(<TalkSettingsPanel />);

  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));

  expect(await screen.findByText(TEST_REFUSED)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: TEST_MIC })).toBeInTheDocument();
});

test('the microphones of this browser are offered by name, with the browser default first', async () => {
  installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  // The browser answers with its microphones after a moment.
  await act(() => Promise.resolve());

  fireEvent.click(screen.getByRole('combobox', { name: 'Microphone' }));

  const options = await screen.findAllByRole('option');
  expect(options.map((option) => option.textContent)).toEqual(['Browser default', 'USB headset']);
});

test('reset brings back the defaults', () => {
  installFakeMicrophone({ devices: MICS });
  window.localStorage.setItem(
    'bullseye.talk.v1',
    JSON.stringify({ ...TALK_DEFAULTS, voice: { ...TALK_DEFAULTS.voice, boostDb: 18 } }),
  );
  render(<TalkSettingsPanel />);

  fireEvent.click(screen.getByRole('button', { name: RESET_TALK }));

  expect(talkSettings()).toEqual(TALK_DEFAULTS);
});

test('a processor’s own settings show only while it is on', () => {
  installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  chooseManual();

  // The compressor is on by default, with its threshold, ratio and gain; the gate is off.
  expect(screen.getByRole('slider', { name: /Compressor gain/ })).toBeInTheDocument();
  expect(screen.queryByRole('slider', { name: /Gate opens above/ })).toBeNull();

  fireEvent.click(screen.getByRole('switch', { name: 'Compressor' }));
  fireEvent.click(screen.getByRole('switch', { name: 'Noise gate' }));

  for (const name of [/Compress above/, /Ratio/, /Compressor gain/]) {
    expect(screen.queryByRole('slider', { name })).toBeNull();
  }
  expect(screen.getByRole('slider', { name: /Gate opens above/ })).toBeInTheDocument();
});

test('the compressor gain is its own setting', () => {
  installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  chooseManual();

  fireEvent.change(screen.getByRole('slider', { name: /Compressor gain/ }), {
    target: { value: '4' },
  });

  expect(talkSettings().voice.compressor.gainDb).toBe(4);
  expect(talkSettings().voice.boostDb).toBe(0);
});

test('automatic loudness is the default and needs no boost or compressor; Manual shows them', () => {
  installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);

  expect(screen.getByRole('radio', { name: 'Automatic' })).toBeChecked();
  expect(screen.queryByRole('slider', { name: /Boost/ })).toBeNull();
  expect(screen.queryByRole('switch', { name: 'Compressor' })).toBeNull();
  // The gate is about noise, not level: it is there in both.
  expect(screen.getByRole('switch', { name: 'Noise gate' })).toBeInTheDocument();

  chooseManual();

  expect(talkSettings().voice.mode).toBe('manual');
  expect(screen.getByRole('slider', { name: /Boost/ })).toBeInTheDocument();
  expect(screen.getByRole('switch', { name: 'Compressor' })).toBeInTheDocument();
});
