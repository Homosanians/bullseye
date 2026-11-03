/* global registerProcessor, sampleRate, AudioWorkletProcessor */
/*
 * The microphone's worklet for push-to-talk (Task 19, D15): it takes the microphone at the audio
 * context's own rate (often 48 kHz; a browser need not give a 16 kHz context) and sends the box
 * frames of 20 ms of 16 kHz mono signed 16-bit little-endian PCM, 640 bytes, with the frame's
 * level for the meter. Served from this origin as a module file (`?url` in micCapture.ts), with no
 * imports of its own. The resampler and the framer are plain functions, for the tests.
 */

/** The rate the box takes (D15). */
export const TALK_RATE = 16000;
/** 20 ms at 16 kHz. */
export const FRAME_SAMPLES = 320;
/** Two bytes a sample. */
export const FRAME_BYTES = FRAME_SAMPLES * 2;

/**
 * A resampler from `inputRate` down to 16 kHz: each output sample is the mean of the input over
 * its own span (a box filter, which is also the low-pass against aliasing), the fraction of a
 * sample at a span's edge carried into the next span and across the worklet's 128-sample blocks.
 *
 * @param {number} inputRate
 * @returns {(input: Float32Array, out: (sample: number) => void) => void}
 */
export function createResampler(inputRate) {
  const span = inputRate / TALK_RATE;
  let sum = 0;
  let filled = 0;
  return (input, out) => {
    for (const sample of input) {
      let left = 1;
      while (left > 0) {
        const take = Math.min(left, span - filled);
        sum += sample * take;
        filled += take;
        left -= take;
        if (filled >= span - 1e-9) {
          out(sum / span);
          sum = 0;
          filled = 0;
        }
      }
    }
  };
}

/**
 * Turns the microphone's samples at `inputRate` into 640-byte frames; `onFrame` gets each frame
 * and its level, the root mean square of the frame from 0 to 1.
 *
 * @param {number} inputRate
 * @param {(frame: ArrayBuffer, level: number) => void} onFrame
 * @returns {(input: Float32Array) => void}
 */
export function createTalkFramer(inputRate, onFrame) {
  const resample = createResampler(inputRate);
  let frame = new ArrayBuffer(FRAME_BYTES);
  let view = new DataView(frame);
  let count = 0;
  let squares = 0;
  /** @param {number} sample */
  const put = (sample) => {
    const clipped = Math.max(-1, Math.min(1, sample));
    view.setInt16(count * 2, Math.round(clipped < 0 ? clipped * 0x8000 : clipped * 0x7fff), true);
    squares += clipped * clipped;
    count += 1;
    if (count === FRAME_SAMPLES) {
      const level = Math.sqrt(squares / FRAME_SAMPLES);
      const done = frame;
      frame = new ArrayBuffer(FRAME_BYTES);
      view = new DataView(frame);
      count = 0;
      squares = 0;
      onFrame(done, level);
    }
  };
  return (input) => {
    resample(input, put);
  };
}

if (typeof registerProcessor === 'function') {
  class TalkProcessor extends AudioWorkletProcessor {
    constructor() {
      super();
      this.push = createTalkFramer(sampleRate, (frame, level) => {
        this.port.postMessage({ frame, level }, [frame]);
      });
    }

    /**
     * @param {Float32Array[][]} inputs
     * @param {Float32Array[][]} outputs
     */
    process(inputs, outputs) {
      // The node takes one channel (micCapture.ts): the browser mixes the microphone down to it.
      const channel = inputs[0]?.[0];
      if (channel) this.push(channel);
      // Its one output reaches the speakers only so that the browser runs it: silence, always.
      for (const output of outputs) for (const out of output) out.fill(0);
      return true;
    }
  }
  registerProcessor('bullseye-talk', TalkProcessor);
}
