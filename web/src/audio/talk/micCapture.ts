// Never inlined: a worklet is loaded from this origin as a file, not from a data: address.
import workletUrl from './talkWorklet.js?url&no-inline';
import type { VoiceSettings } from './talkWorklet.js';
import { TALK_DEFAULTS, noiseLimit, type TalkSettings } from './talkSettings';
import type { DenoiseState } from './denoise/denoiseMessages';
import { openDenoiseTalk, type DenoiseTalk } from './denoise/denoiseTalks';
import type { DenoiseStats } from './denoise/denoiseStream';

/**
 * Why the microphone could not be had: the browser (or the person) refused it, or the page is not
 * on a secure address, where a browser offers no microphone at all.
 */
export type MicFailure = 'refused' | 'insecure';

export class MicError extends Error {
  constructor(readonly failure: MicFailure) {
    super(`microphone ${failure}`);
  }
}

/** One 20 ms reading of the voice: its level before and after shaping (0 to 1), and the gate. */
export interface MicMeter {
  input: number;
  output: number;
  gateOpen: boolean;
}

export interface MicHandlers {
  /** A frame of 20 ms of 16 kHz mono signed 16-bit little-endian PCM: 640 bytes (D15). */
  onFrame: (frame: ArrayBuffer) => void;
  /** The level of the last frame as sent, 0 to 1. */
  onLevel: (level: number) => void;
  /** The level before and after shaping, and whether the gate is open (the settings panel's meter). */
  onMeter?: (meter: MicMeter) => void;
  /** With AI noise removal on: whether the model is loading, cleaning the voice, or could not start. */
  onDenoise?: (state: DenoiseState) => void;
  /** With AI noise removal on: how the model keeps up, about once a second. */
  onDenoiseStats?: (stats: DenoiseStats) => void;
}

export interface MicCapture {
  /** Resolves once frames flow; rejects with a `MicError`. */
  ready: Promise<void>;
  /** Stops every track of the microphone and closes the audio; safe at any time, and twice. */
  stop: () => void;
  /** New boost, gate and compressor, from the next sample (the panel's sliders while testing). */
  setVoice: (voice: VoiceSettings) => void;
  /** AI noise removal's strength from the next frame (`noiseLimit`): dB it may take out, or null. */
  setNoiseLimit: (limitDb: number | null) => void;
}

export type StartMicrophone = (handlers: MicHandlers, settings?: TalkSettings) => MicCapture;

/** What the browser is asked for: the chosen microphone, mono, with the browser's processing as set. */
export function micConstraints(settings: TalkSettings): MediaTrackConstraints {
  return {
    ...(settings.microphoneId === null ? {} : { deviceId: { exact: settings.microphoneId } }),
    echoCancellation: settings.echoCancellation,
    noiseSuppression: settings.noiseSuppression,
    autoGainControl: settings.autoGainControl,
    channelCount: 1,
  };
}

/** The voice cleaned up by the browser: no echo of the camera's sound, no hiss, an even level. */
export const MIC_CONSTRAINTS: MediaTrackConstraints = micConstraints(TALK_DEFAULTS);

/** A chosen microphone that is gone (unplugged, another device): the browser's default is used. */
function isMissingDevice(error: unknown): boolean {
  return (
    error instanceof DOMException &&
    (error.name === 'OverconstrainedError' || error.name === 'NotFoundError')
  );
}

/**
 * The microphone through the talk worklet, as `settings` say (this browser's talk settings).
 * Called in the press itself: the audio context is made and resumed before the first wait, as
 * Safari wants of a context that is to run. A stop before the browser has answered stops the
 * tracks as soon as they come.
 */
export const startMicrophone: StartMicrophone = (
  { onFrame, onLevel, onMeter, onDenoise, onDenoiseStats },
  settings = TALK_DEFAULTS,
) => {
  // Read through a function: the checks after each wait see what `stop` set meanwhile.
  const state = { stopped: false };
  const stopped = () => state.stopped;
  let stream: MediaStream | null = null;
  let context: AudioContext | null = null;
  let source: MediaStreamAudioSourceNode | null = null;
  let node: AudioWorkletNode | null = null;
  let denoiser: DenoiseTalk | null = null;
  let voice = settings.voice;

  const release = () => {
    if (stream) for (const track of stream.getTracks()) track.stop();
    stream = null;
    if (node) node.port.onmessage = null;
    source?.disconnect();
    node?.disconnect();
    source = null;
    node = null;
    denoiser?.end();
    denoiser = null;
    if (context && context.state !== 'closed') void context.close().catch(() => undefined);
    context = null;
  };

  const devices = typeof navigator === 'undefined' ? undefined : navigator.mediaDevices;
  if (!window.isSecureContext || typeof devices?.getUserMedia !== 'function') {
    return {
      ready: Promise.reject(new MicError('insecure')),
      stop: () => undefined,
      setVoice: () => undefined,
      setNoiseLimit: () => undefined,
    };
  }
  try {
    context = new AudioContext();
    void context.resume().catch(() => undefined);
  } catch {
    return {
      ready: Promise.reject(new MicError('refused')),
      stop: () => undefined,
      setVoice: () => undefined,
      setNoiseLimit: () => undefined,
    };
  }
  const audio = context;

  const ready = (async () => {
    try {
      try {
        stream = await devices.getUserMedia({ audio: micConstraints(settings) });
      } catch (error) {
        if (settings.microphoneId === null || !isMissingDevice(error)) throw error;
        stream = await devices.getUserMedia({
          audio: micConstraints({ ...settings, microphoneId: null }),
        });
      }
    } catch {
      // Refused by the person or the browser's settings, or no microphone to give: no talk.
      release();
      throw new MicError('refused');
    }
    if (stopped()) {
      release();
      return;
    }
    await audio.audioWorklet.addModule(workletUrl);
    if (stopped()) {
      release();
      return;
    }
    source = audio.createMediaStreamSource(stream);
    const deliver = (data: {
      frame: ArrayBuffer;
      level: number;
      input?: number;
      gateOpen?: boolean;
    }) => {
      if (stopped()) return;
      const { frame, level, input = level, gateOpen = true } = data;
      onFrame(frame);
      onLevel(level);
      onMeter?.({ input, output: level, gateOpen });
    };
    // AI noise removal: the worklet hands the 16 kHz voice to the page's denoising worker, which
    // shapes and frames it after the model. A browser that cannot start it talks without.
    let channel: MessageChannel | null = null;
    let talkNode: AudioWorkletNode | null = null;
    if (settings.aiNoiseRemoval) {
      try {
        const opened = new MessageChannel();
        denoiser = openDenoiseTalk(
          opened.port2,
          voice,
          noiseLimit(settings),
          (message) => {
            if (stopped()) return;
            if ('frame' in message) deliver(message);
            else if ('denoise' in message) onDenoise?.(message.denoise);
            else onDenoiseStats?.(message.denoiseStats);
          },
          // The worker's script would not load (or broke): the worklet frames the voice itself.
          () => {
            denoiser = null;
            talkNode?.port.postMessage({ undenoised: voice });
            if (!stopped()) onDenoise?.('failed');
          },
        );
        channel = opened;
      } catch {
        onDenoise?.('failed');
      }
    }
    // One output, connected to the speakers and silent (the worklet writes zeros): a node that
    // reaches no destination may never be run (WebKit), and then no frame would go out.
    talkNode = new AudioWorkletNode(audio, 'bullseye-talk', {
      numberOfInputs: 1,
      numberOfOutputs: 1,
      outputChannelCount: [1],
      channelCount: 1,
      channelCountMode: 'explicit',
      channelInterpretation: 'speakers',
      processorOptions: { voice, denoise: channel !== null },
    });
    node = talkNode;
    if (channel) talkNode.port.postMessage({ denoisePort: channel.port1 }, [channel.port1]);
    talkNode.port.onmessage = (
      event: MessageEvent<{
        frame: ArrayBuffer;
        level: number;
        input?: number;
        gateOpen?: boolean;
      }>,
    ) => {
      deliver(event.data);
    };
    source.connect(talkNode);
    talkNode.connect(audio.destination);
  })();
  // A failure after the microphone was had (the worklet would not load) stops it too.
  ready.catch(() => {
    release();
  });

  return {
    ready,
    stop: () => {
      state.stopped = true;
      release();
    },
    setVoice: (next) => {
      voice = next;
      if (denoiser) denoiser.setVoice(next);
      else node?.port.postMessage({ voice: next });
    },
    setNoiseLimit: (next) => {
      denoiser?.setLimit(next);
    },
  };
};
