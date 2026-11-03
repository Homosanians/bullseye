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
 * @typedef {{ enabled: boolean, thresholdDb: number }} GateSettings
 * @typedef {{ enabled: boolean, thresholdDb: number, ratio: number }} CompressorSettings
 * @typedef {{ boostDb: number, gate: GateSettings, compressor: CompressorSettings }} VoiceSettings
 */

/** Shaping off: the voice is sent exactly as captured. @type {VoiceSettings} */
export const VOICE_OFF = {
  boostDb: 0,
  gate: { enabled: false, thresholdDb: -45 },
  compressor: { enabled: false, thresholdDb: -30, ratio: 3 },
};

/** How fast the level follower rises and falls, in seconds. */
const FOLLOW_RISE = 0.005;
const FOLLOW_FALL = 0.12;
/** How long the gate stays open after the voice drops below its threshold, and how far below it closes. */
const GATE_HOLD = 0.15;
const GATE_HYSTERESIS_DB = 4;
/** How fast the gate opens and closes, and how far it turns the voice down when shut. */
const GATE_OPEN = 0.002;
const GATE_CLOSE = 0.06;
const GATE_FLOOR_DB = -40;
/** The compressor's soft knee, in decibels, centred on its threshold. */
const KNEE_DB = 6;
/** Above this the voice is bent smoothly towards full scale instead of being clipped. */
const LIMIT_FROM = 0.9;

/** @param {number} db */
const dbToGain = (db) => 10 ** (db / 20);
/** @param {number} gain */
const gainToDb = (gain) => 20 * Math.log10(Math.max(gain, 1e-9));
/**
 * A one-pole smoothing coefficient for a time constant of `seconds` at `rate`.
 * @param {number} seconds
 * @param {number} rate
 */
const coefficient = (seconds, rate) => Math.exp(-1 / (seconds * rate));

/** @param {VoiceSettings} settings */
function isOff(settings) {
  return settings.boostDb === 0 && !settings.gate.enabled && !settings.compressor.enabled;
}

/**
 * The voice shaping of a talk, one sample at a time at `rate`: a boost, then a noise gate (closed
 * below its threshold, held open a moment after a word so its quiet end is kept), then a
 * compressor (above its threshold the level rises by 1/ratio, and the whole voice is raised by half
 * of what that takes off at full scale, so quiet speech comes up), then a soft limit below full
 * scale. With everything off it returns each sample untouched.
 *
 * @param {number} rate
 * @param {VoiceSettings} initial
 */
export function createVoiceShaper(rate, initial) {
  let settings = initial;
  let boost = dbToGain(settings.boostDb);
  const rise = coefficient(FOLLOW_RISE, rate);
  const fall = coefficient(FOLLOW_FALL, rate);
  const gateRise = coefficient(GATE_OPEN, rate);
  const gateFall = coefficient(GATE_CLOSE, rate);
  const gateFloor = dbToGain(GATE_FLOOR_DB);
  const holdSamples = Math.round(GATE_HOLD * rate);
  let level = 0;
  let open = false;
  let held = 0;
  let gateGain = gateFloor;

  return {
    /** @param {VoiceSettings} next */
    setSettings(next) {
      settings = next;
      boost = dbToGain(next.boostDb);
    },
    gateOpen: () => !settings.gate.enabled || open,
    /** @param {number} sample */
    process(sample) {
      if (isOff(settings)) return sample;
      let value = sample * boost;
      const size = Math.abs(value);
      level = size > level ? rise * level + (1 - rise) * size : fall * level + (1 - fall) * size;
      const levelDb = gainToDb(level);

      if (settings.gate.enabled) {
        const threshold = settings.gate.thresholdDb;
        if (levelDb >= threshold) {
          open = true;
          held = holdSamples;
        } else if (levelDb < threshold - GATE_HYSTERESIS_DB) {
          if (held > 0) held -= 1;
          else open = false;
        }
        const target = open ? 1 : gateFloor;
        const speed = target > gateGain ? gateRise : gateFall;
        gateGain = speed * gateGain + (1 - speed) * target;
        value *= gateGain;
      }

      if (settings.compressor.enabled) {
        const { thresholdDb, ratio } = settings.compressor;
        const slope = 1 - 1 / Math.max(1, ratio);
        const over = levelDb - thresholdDb;
        let reductionDb = 0;
        if (over >= KNEE_DB / 2) reductionDb = slope * over;
        else if (over > -KNEE_DB / 2)
          reductionDb = (slope * (over + KNEE_DB / 2) ** 2) / (2 * KNEE_DB);
        const makeupDb = (slope * -thresholdDb) / 2;
        value *= dbToGain(makeupDb - reductionDb);
      }

      const magnitude = Math.abs(value);
      if (magnitude > LIMIT_FROM) {
        const room = 1 - LIMIT_FROM;
        value = Math.sign(value) * (LIMIT_FROM + room * Math.tanh((magnitude - LIMIT_FROM) / room));
      }
      return value;
    },
  };
}

/**
 * Turns the microphone's samples at `inputRate` into 640-byte frames, shaped by `voice` at 16 kHz;
 * `onFrame` gets each frame, its level (the root mean square of what is sent, 0 to 1), the level
 * before shaping, and whether the gate is open. The returned function's `setVoice` changes the
 * shaping from the next sample.
 *
 * @param {number} inputRate
 * @param {(frame: ArrayBuffer, level: number, info: { input: number, gateOpen: boolean }) => void} onFrame
 * @param {VoiceSettings} [voice]
 * @returns {((input: Float32Array) => void) & { setVoice: (next: VoiceSettings) => void }}
 */
export function createTalkFramer(inputRate, onFrame, voice = VOICE_OFF) {
  const resample = createResampler(inputRate);
  const shaper = createVoiceShaper(TALK_RATE, voice);
  let frame = new ArrayBuffer(FRAME_BYTES);
  let view = new DataView(frame);
  let count = 0;
  let squares = 0;
  let inputSquares = 0;
  /** @param {number} raw */
  const put = (raw) => {
    const clipped = Math.max(-1, Math.min(1, shaper.process(raw)));
    view.setInt16(count * 2, Math.round(clipped < 0 ? clipped * 0x8000 : clipped * 0x7fff), true);
    squares += clipped * clipped;
    inputSquares += raw * raw;
    count += 1;
    if (count === FRAME_SAMPLES) {
      const level = Math.sqrt(squares / FRAME_SAMPLES);
      const input = Math.sqrt(inputSquares / FRAME_SAMPLES);
      const done = frame;
      frame = new ArrayBuffer(FRAME_BYTES);
      view = new DataView(frame);
      count = 0;
      squares = 0;
      inputSquares = 0;
      onFrame(done, level, { input, gateOpen: shaper.gateOpen() });
    }
  };
  /** @param {Float32Array} input */
  const push = (input) => {
    resample(input, put);
  };
  push.setVoice = shaper.setSettings;
  return push;
}

if (typeof registerProcessor === 'function') {
  class TalkProcessor extends AudioWorkletProcessor {
    /** @param {{ processorOptions?: { voice?: VoiceSettings } }} [options] */
    constructor(options) {
      super();
      this.push = createTalkFramer(
        sampleRate,
        (frame, level, info) => {
          this.port.postMessage({ frame, level, input: info.input, gateOpen: info.gateOpen }, [
            frame,
          ]);
        },
        options?.processorOptions?.voice ?? VOICE_OFF,
      );
      // New shaping from the page (the settings panel) takes effect at once.
      this.port.onmessage = (/** @type {MessageEvent<{ voice?: VoiceSettings }>} */ event) => {
        if (event.data?.voice) this.push.setVoice(event.data.voice);
      };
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
