import { TALK_RATE, createTalkFramer, type VoiceSettings } from '../talkWorklet.js';
import type { DenoiseMessage } from './denoiseMessages';
import { createDenoiseStream, type FrameModel } from './denoiseStream';

/** How often the page hears how the model keeps up. */
export const STATS_EVERY_MS = 1000;

/** Where the voice of a talk comes in: the worklet's end of a `MessageChannel`. */
export interface VoicePort {
  onmessage: ((event: MessageEvent<{ samples?: Float32Array }>) => void) | null;
  close: () => void;
}

export interface DenoiseServiceOptions {
  /**
   * Loads ONNX Runtime and GTCRN once; each call of what it resolves to gives a model with its
   * memory empty, for a new talk.
   */
  load: () => Promise<() => FrameModel>;
  post: (message: DenoiseMessage, transfer?: Transferable[]) => void;
  every?: (ms: number, run: () => void) => () => void;
}

/**
 * The denoising worker's work (`denoiseWorker.ts` is only its wiring), kept for as long as the
 * page keeps the worker: the model is loaded at the first talk and used again by every later
 * one, so that a press of Hold to talk after the first is cleaned from its first word. Each talk
 * gets a stream, a framer and a model memory of its own.
 */
export function createDenoiseService({
  load,
  post,
  every = (ms, run) => {
    const timer = setInterval(run, ms);
    return () => {
      clearInterval(timer);
    };
  },
}: DenoiseServiceOptions) {
  let loading: Promise<() => FrameModel> | null = null;
  let failed = false;
  let current: {
    talk: number;
    framer: ReturnType<typeof createTalkFramer>;
    stream: ReturnType<typeof createDenoiseStream>;
    port: VoicePort;
    stopStats: () => void;
  } | null = null;

  const end = () => {
    if (!current) return;
    current.stream.stop();
    current.stopStats();
    current.port.onmessage = null;
    current.port.close();
    current = null;
  };

  return {
    start(talk: number, port: VoicePort, voice: VoiceSettings, limitDb: number | null = null) {
      end();
      // The microphone's own level for the meter, over what came in since the last frame went out.
      let rawSquares = 0;
      let rawCount = 0;
      const framer = createTalkFramer(
        TALK_RATE,
        (frame, level, info) => {
          const input = rawCount > 0 ? Math.sqrt(rawSquares / rawCount) : info.input;
          rawSquares = 0;
          rawCount = 0;
          post({ talk, frame, level, input, gateOpen: info.gateOpen }, [frame]);
        },
        voice,
      );
      const stream = createDenoiseStream({
        onSamples: (samples) => {
          framer(samples);
        },
        onError: (error) => {
          post({ talk, denoise: 'failed', reason: String(error) });
        },
      });
      stream.setLimit(limitDb);
      port.onmessage = (event) => {
        const { samples } = event.data;
        if (!samples) return;
        for (const sample of samples) rawSquares += sample * sample;
        rawCount += samples.length;
        stream.push(samples);
      };
      const stopStats = every(STATS_EVERY_MS, () => {
        post({ talk, denoiseStats: stream.stats() });
      });
      current = { talk, framer, stream, port, stopStats };

      if (failed) {
        post({ talk, denoise: 'failed' });
        return;
      }
      post({ talk, denoise: 'loading' });
      loading ??= load();
      loading.then(
        (fresh) => {
          if (current?.talk !== talk) return;
          stream.setModel(fresh());
          post({ talk, denoise: 'on' });
        },
        (error: unknown) => {
          failed = true;
          if (current?.talk === talk) post({ talk, denoise: 'failed', reason: String(error) });
        },
      );
    },
    setVoice(voice: VoiceSettings) {
      current?.framer.setVoice(voice);
    },
    setLimit(limitDb: number | null) {
      current?.stream.setLimit(limitDb);
    },
    end(talk: number) {
      if (current?.talk === talk) end();
    },
  };
}
