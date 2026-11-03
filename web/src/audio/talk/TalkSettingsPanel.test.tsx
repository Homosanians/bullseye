import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { installFakeMicrophone } from './fakeMicrophone';
import {
  AI_FAILED,
  AI_LOADING,
  AI_NOISE_REMOVAL,
  AI_STRENGTH,
  AI_WITH_BROWSER_SUPPRESSION,
  KEPT_HERE,
  PLAY_PREVIEW,
  RESET_TALK,
  STOP_TEST,
  TEST_MIC,
  TEST_REFUSED,
  TalkSettingsPanel,
} from './TalkSettingsPanel';
import { TALK_DEFAULTS, resetTalkSettingsForTests, talkSettings } from './talkSettings';
import { resetDenoiseTalksForTests } from './denoise/denoiseTalks';

/*
 * The talk settings panel over the fake microphone: the microphone code (micCapture.ts) runs for
 * real on top of it, and the settings are kept in this browser's storage.
 */

afterEach(() => {
  window.localStorage.clear();
  resetTalkSettingsForTests();
  resetDenoiseTalksForTests();
  FakeWorker.made = 0;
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

test('AI noise removal is off by default; on, it suggests the browser’s noise suppression off', () => {
  installFakeMicrophone({ devices: MICS });
  render(<TalkSettingsPanel />);
  const ai = screen.getByRole('switch', { name: AI_NOISE_REMOVAL });
  expect(ai).not.toBeChecked();
  expect(screen.queryByText(AI_WITH_BROWSER_SUPPRESSION)).toBeNull();

  fireEvent.click(ai);
  expect(talkSettings().aiNoiseRemoval).toBe(true);
  expect(screen.getByText(AI_WITH_BROWSER_SUPPRESSION)).toBeInTheDocument();
  // Only suggested: the browser's own is left as it was until it is turned off by hand.
  expect(talkSettings().noiseSuppression).toBe(true);

  fireEvent.click(screen.getByRole('switch', { name: 'Noise suppression' }));
  expect(screen.queryByText(AI_WITH_BROWSER_SUPPRESSION)).toBeNull();
});

test('a browser that cannot start the denoising worker tests, and talks, without it', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  vi.stubGlobal('Worker', undefined);
  window.localStorage.setItem(
    'bullseye.talk.v1',
    JSON.stringify({ ...TALK_DEFAULTS, aiNoiseRemoval: true }),
  );
  render(<TalkSettingsPanel />);
  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });

  expect(mic.nodes[0]?.options).toMatchObject({ processorOptions: { denoise: false } });
  expect(screen.getByText(AI_FAILED)).toBeInTheDocument();
  act(() => {
    mic.speak(0.1, 0.01);
  });
  expect(screen.getByRole('meter', { name: 'Sent level' })).toHaveAttribute(
    'aria-valuetext',
    '-20 dB',
  );
});

/** A stand-in for the denoising worker: what it was sent, and a way to answer as it would. */
class FakeWorker {
  static last: FakeWorker | null = null;
  static made = 0;
  posted: unknown[] = [];
  terminated = false;
  onmessage: ((event: MessageEvent) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  constructor(
    readonly url: URL,
    readonly options: WorkerOptions,
  ) {
    FakeWorker.last = this;
    FakeWorker.made += 1;
  }
  postMessage(message: unknown) {
    this.posted.push(message);
  }
  terminate() {
    this.terminated = true;
  }
  /** The number of the talk last started on this worker. */
  get talk(): number {
    const starts = this.posted.filter(
      (message): message is { start: { talk: number } } =>
        typeof message === 'object' && message !== null && 'start' in message,
    );
    return starts.at(-1)?.start.talk ?? 0;
  }
  say(data: object) {
    this.onmessage?.(new MessageEvent('message', { data: { talk: this.talk, ...data } }));
  }
}

test('with AI noise removal on, the voice goes worklet to worker, and the panel shows how it keeps up', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  vi.stubGlobal('Worker', FakeWorker);
  window.localStorage.setItem(
    'bullseye.talk.v1',
    JSON.stringify({
      ...TALK_DEFAULTS,
      aiNoiseRemoval: true,
      // Manual: the boost is shown, to change the shaping the worker now does.
      voice: { ...TALK_DEFAULTS.voice, mode: 'manual' },
    }),
  );
  render(<TalkSettingsPanel />);
  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });
  const worker = FakeWorker.last as unknown as FakeWorker;
  expect(worker.options).toMatchObject({ type: 'module' });
  expect(mic.nodes[0]?.options).toMatchObject({ processorOptions: { denoise: true } });
  expect(worker.posted[0]).toMatchObject({ start: { voice: { mode: 'manual' } } });
  const toNode = vi.mocked(mic.nodes[0]?.port.postMessage);
  expect(toNode?.mock.calls[0]?.[0]).toHaveProperty('denoisePort');

  act(() => {
    worker.say({ denoise: 'loading' });
  });
  expect(screen.getByText(AI_LOADING)).toBeInTheDocument();
  act(() => {
    worker.say({ denoise: 'on' });
    worker.say({ denoiseStats: { hops: 60, meanMs: 1.14, maxMs: 3, skipped: 0 } });
    worker.say({ frame: new ArrayBuffer(640), level: 0.1, input: 0.01, gateOpen: true });
  });
  expect(
    screen.getByText('AI noise removal is on: 1.1 ms of work for every 16 ms of voice.'),
  ).toBeInTheDocument();
  expect(screen.getByRole('meter', { name: 'Sent level' })).toHaveAttribute(
    'aria-valuetext',
    '-20 dB',
  );

  // The shaping now lives in the worker.
  fireEvent.change(screen.getByRole('slider', { name: /Boost/ }), { target: { value: '6' } });
  expect(worker.posted.at(-1)).toMatchObject({ voice: { boostDb: 6 } });

  // Its script would not load: the worklet frames the voice itself after all.
  act(() => {
    worker.onerror?.(new Event('error'));
  });
  expect(worker.terminated).toBe(true);
  expect(toNode?.mock.lastCall?.[0]).toMatchObject({ undenoised: { boostDb: 6 } });
  expect(screen.getByText(AI_FAILED)).toBeInTheDocument();
});

test('turning AI noise removal on during a test opens the microphone again', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  vi.stubGlobal('Worker', FakeWorker);
  render(<TalkSettingsPanel />);
  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });
  fireEvent.click(screen.getByRole('switch', { name: AI_NOISE_REMOVAL }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(2);
  });
  expect(mic.nodes[1]?.options).toMatchObject({ processorOptions: { denoise: true } });
});

test('the next test, like the next press of Hold to talk, keeps the worker and its loaded model', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  vi.stubGlobal('Worker', FakeWorker);
  window.localStorage.setItem(
    'bullseye.talk.v1',
    JSON.stringify({ ...TALK_DEFAULTS, aiNoiseRemoval: true }),
  );
  render(<TalkSettingsPanel />);
  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });
  const worker = FakeWorker.last as unknown as FakeWorker;
  const first = worker.talk;
  fireEvent.click(screen.getByRole('button', { name: STOP_TEST }));
  expect(worker.terminated).toBe(false);
  expect(worker.posted.at(-1)).toEqual({ end: first });

  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(2);
  });
  expect(FakeWorker.made).toBe(1);
  expect(worker.posted.at(-1)).toMatchObject({ start: { talk: first + 1 } });
  // What the first talk still had on its way is not shown in the second.
  act(() => {
    worker.onmessage?.(new MessageEvent('message', { data: { talk: first, denoise: 'failed' } }));
  });
  expect(screen.queryByText(AI_FAILED)).toBeNull();
});

test('the strength shows only with AI noise removal on, and a running test takes it at once', async () => {
  const mic = installFakeMicrophone({ devices: MICS });
  vi.stubGlobal('Worker', FakeWorker);
  render(<TalkSettingsPanel />);
  expect(screen.queryByRole('slider', { name: new RegExp(AI_STRENGTH) })).toBeNull();
  fireEvent.click(screen.getByRole('switch', { name: AI_NOISE_REMOVAL }));
  const strength = screen.getByRole('slider', { name: new RegExp(AI_STRENGTH) });
  expect(strength).toHaveAttribute('aria-valuetext', 'Full');

  fireEvent.click(screen.getByRole('button', { name: TEST_MIC }));
  await waitFor(() => {
    expect(mic.nodes).toHaveLength(1);
  });
  const worker = FakeWorker.last as unknown as FakeWorker;
  expect(worker.posted.at(-1)).toMatchObject({ start: { limitDb: null } });

  fireEvent.change(strength, { target: { value: '15' } });
  expect(talkSettings().aiNoiseLimitDb).toBe(15);
  expect(worker.posted.at(-1)).toEqual({ limitDb: 15 });
  // The same microphone and worker go on: only the strength changed.
  expect(mic.getUserMedia).toHaveBeenCalledTimes(1);
  expect(FakeWorker.made).toBe(1);
});
