/// <reference lib="webworker" />
/*
 * AI noise removal for a talk (micCapture.ts starts it only when the setting is on): the
 * worklet's 16 kHz voice comes in on a port of its own, goes through GTCRN (`denoiseStream.ts`),
 * then through the same boost, gate, compressor and framing as without it (`createTalkFramer`),
 * and the 640-byte frames go to the page as the worklet's would. ONNX Runtime and the model are
 * loaded here, from this origin, after the voice has started: until they are ready, and if they
 * cannot be, the voice goes on uncleaned rather than late or cut.
 */
import modelUrl from './gtcrn_simple.onnx?url';
import wasmUrl from 'onnxruntime-web/ort-wasm-simd-threaded.wasm?url';
import { TALK_RATE, createTalkFramer, type VoiceSettings } from '../talkWorklet.js';
import { createDenoiseStream } from './denoiseStream';
import { createGtcrnModel } from './gtcrnModel';
import type { DenoiseMessage } from './denoiseMessages';

declare const self: DedicatedWorkerGlobalScope;

/** How often the page hears how the model keeps up. */
const STATS_EVERY_MS = 1000;

const post = (message: DenoiseMessage, transfer: Transferable[] = []) => {
  self.postMessage(message, transfer);
};

let framer: ReturnType<typeof createTalkFramer> | null = null;
let stream: ReturnType<typeof createDenoiseStream> | null = null;

function start(port: MessagePort, voice: VoiceSettings) {
  // The microphone's own level for the meter, over what came in since the last frame went out.
  let rawSquares = 0;
  let rawCount = 0;
  const talk = createTalkFramer(
    TALK_RATE,
    (frame, level, info) => {
      const input = rawCount > 0 ? Math.sqrt(rawSquares / rawCount) : info.input;
      rawSquares = 0;
      rawCount = 0;
      post({ frame, level, input, gateOpen: info.gateOpen }, [frame]);
    },
    voice,
  );
  framer = talk;
  const voiceStream = createDenoiseStream({
    onSamples: (samples) => {
      talk(samples);
    },
    onError: (error) => {
      post({ denoise: 'failed', reason: String(error) });
    },
  });
  stream = voiceStream;
  port.onmessage = (event: MessageEvent<{ samples?: Float32Array }>) => {
    const { samples } = event.data;
    if (!samples) return;
    for (const sample of samples) rawSquares += sample * sample;
    rawCount += samples.length;
    voiceStream.push(samples);
  };
  setInterval(() => {
    post({ denoiseStats: voiceStream.stats() });
  }, STATS_EVERY_MS);

  post({ denoise: 'loading' });
  void (async () => {
    try {
      const ort = await import('onnxruntime-web/wasm');
      // From this origin only (the box may have no internet), and on this thread: threads would
      // need a cross-origin-isolated page, and the model is small.
      ort.env.wasm.wasmPaths = { wasm: new URL(wasmUrl, self.location.href).href };
      ort.env.wasm.numThreads = 1;
      ort.env.wasm.proxy = false;
      const session = await ort.InferenceSession.create(
        new URL(modelUrl, self.location.href).href,
        {
          executionProviders: ['wasm'],
          graphOptimizationLevel: 'all',
        },
      );
      voiceStream.setModel(
        createGtcrnModel(session, (data, shape) => new ort.Tensor('float32', data, [...shape])),
      );
      post({ denoise: 'on' });
    } catch (error) {
      post({ denoise: 'failed', reason: String(error) });
    }
  })();
}

self.onmessage = (
  event: MessageEvent<{
    start?: { port: MessagePort; voice: VoiceSettings };
    voice?: VoiceSettings;
  }>,
) => {
  const { data } = event;
  if (data.start && !stream) start(data.start.port, data.start.voice);
  if (data.voice) framer?.setVoice(data.voice);
};
