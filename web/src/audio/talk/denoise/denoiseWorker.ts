/// <reference lib="webworker" />
/*
 * AI noise removal for a talk (micCapture.ts starts it when the setting is on and keeps it for
 * the next talk): the worklet's 16 kHz voice comes in on a port of its own, goes through GTCRN,
 * then through the same boost, gate, compressor and framing as without it, and the 640-byte
 * frames go to the page as the worklet's would (`denoiseService.ts`). ONNX Runtime and the model
 * are loaded here, from this origin, once: until they are ready, and if they cannot be, the voice
 * goes on uncleaned rather than late or cut.
 */
import modelUrl from './gtcrn_simple.onnx?url';
import wasmUrl from 'onnxruntime-web/ort-wasm-simd-threaded.wasm?url';
import type { DenoiseCommand, DenoiseMessage } from './denoiseMessages';
import { createDenoiseService } from './denoiseService';
import { createGtcrnModel } from './gtcrnModel';

declare const self: DedicatedWorkerGlobalScope;

const service = createDenoiseService({
  post: (message: DenoiseMessage, transfer: Transferable[] = []) => {
    self.postMessage(message, transfer);
  },
  load: async () => {
    const ort = await import('onnxruntime-web/wasm');
    // From this origin only (the box may have no internet), and on this thread: threads would
    // need a cross-origin-isolated page, and the model is small.
    ort.env.wasm.wasmPaths = { wasm: new URL(wasmUrl, self.location.href).href };
    ort.env.wasm.numThreads = 1;
    ort.env.wasm.proxy = false;
    const session = await ort.InferenceSession.create(new URL(modelUrl, self.location.href).href, {
      executionProviders: ['wasm'],
      graphOptimizationLevel: 'all',
    });
    return () =>
      createGtcrnModel(session, (data, shape) => new ort.Tensor('float32', data, [...shape]));
  },
});

self.onmessage = (event: MessageEvent<DenoiseCommand>) => {
  const { data } = event;
  if ('start' in data)
    service.start(data.start.talk, data.start.port, data.start.voice, data.start.limitDb);
  else if ('voice' in data) service.setVoice(data.voice);
  else if ('limitDb' in data) service.setLimit(data.limitDb);
  else service.end(data.end);
};
