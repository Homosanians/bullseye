import { expect, test } from 'vitest';
import {
  TALK_RATE,
  VOICE_OFF,
  createTalkFramer,
  createVoiceShaper,
  type VoiceSettings,
} from './talkWorklet.js';

/*
 * The voice shaping of a talk: a boost, a noise gate and a compressor, run on the 16 kHz voice
 * before it is cut into frames. Off, it leaves the voice exactly as captured.
 */

const dbToGain = (db: number) => 10 ** (db / 20);
const gainToDb = (gain: number) => 20 * Math.log10(gain);

/** `seconds` of a 300 Hz tone at `db` below full scale, at the talk's rate. */
function tone(db: number, seconds: number): number[] {
  const amplitude = dbToGain(db);
  return Array.from(
    { length: Math.round(TALK_RATE * seconds) },
    (_, i) => amplitude * Math.sin((2 * Math.PI * 300 * i) / TALK_RATE),
  );
}

/** The peak of the last `seconds` of what the shaper made of `input`. */
function peakAfter(settings: VoiceSettings, input: number[], seconds = 0.2): number {
  const shaper = createVoiceShaper(TALK_RATE, settings);
  const out = input.map((sample) => shaper.process(sample));
  return Math.max(...out.slice(-Math.round(TALK_RATE * seconds)).map(Math.abs));
}

test('off, the voice is passed exactly as captured', () => {
  const input = tone(-12, 0.1);
  const shaper = createVoiceShaper(TALK_RATE, VOICE_OFF);

  expect(input.map((sample) => shaper.process(sample))).toEqual(input);
});

test('a boost raises the voice by its decibels', () => {
  const peak = peakAfter({ ...VOICE_OFF, boostDb: 6 }, tone(-30, 0.5));

  expect(gainToDb(peak)).toBeCloseTo(-24, 0);
});

test('the gate closes on quiet noise below its threshold and opens for a voice above it', () => {
  const gate = { ...VOICE_OFF, gate: { enabled: true, thresholdDb: -45 } };

  const noise = peakAfter(gate, tone(-60, 1));
  const voice = peakAfter(gate, tone(-20, 1));

  expect(gainToDb(noise)).toBeLessThan(-60 - 30);
  expect(gainToDb(voice)).toBeCloseTo(-20, 0);
});

test('the gate holds open through a short dip, so a quiet end of a word is kept', () => {
  const shaper = createVoiceShaper(TALK_RATE, {
    ...VOICE_OFF,
    gate: { enabled: true, thresholdDb: -45 },
  });
  for (const sample of tone(-20, 0.5)) shaper.process(sample);
  const dip = tone(-55, 0.1).map((sample) => shaper.process(sample));

  expect(shaper.gateOpen()).toBe(true);
  expect(gainToDb(Math.max(...dip.map(Math.abs)))).toBeGreaterThan(-58);
});

test('the compressor brings quiet and loud speech closer together and its gain lifts the quiet part', () => {
  const compressor = {
    ...VOICE_OFF,
    compressor: { enabled: true, thresholdDb: -30, ratio: 3, gainDb: 10 },
  };

  const quiet = gainToDb(peakAfter(compressor, tone(-40, 1)));
  const loud = gainToDb(peakAfter(compressor, tone(-10, 1)));

  // 30 dB apart going in; 20 dB above the threshold at 3:1 takes 13 dB off the loud one.
  expect(loud - quiet).toBeGreaterThan(14);
  expect(loud - quiet).toBeLessThan(19);
  expect(quiet).toBeCloseTo(-40 + 10, 0);
});

test('the compressor gain is its own: at 0 dB a voice below the threshold leaves as it came', () => {
  const at = (gainDb: number) =>
    gainToDb(
      peakAfter(
        { ...VOICE_OFF, compressor: { enabled: true, thresholdDb: -30, ratio: 3, gainDb } },
        tone(-45, 1),
      ),
    );

  expect(at(0)).toBeCloseTo(-45, 0);
  expect(at(6) - at(0)).toBeCloseTo(6, 0);
});

test('the boost comes before the compressor: a boosted voice is compressed, not raised past it', () => {
  const settings = (boostDb: number) => ({
    ...VOICE_OFF,
    boostDb,
    compressor: { enabled: true, thresholdDb: -30, ratio: 4, gainDb: 0 },
  });
  // -20 dB is 10 above the threshold; boosted by 12 it is 22 above, and at 4:1 comes out 3 dB higher.
  const plain = gainToDb(peakAfter(settings(0), tone(-20, 1)));
  const boosted = gainToDb(peakAfter(settings(12), tone(-20, 1)));

  expect(boosted - plain).toBeCloseTo(3, 0);
});

test('however much it is raised, the voice never goes past full scale', () => {
  const settings = {
    boostDb: 24,
    gate: { enabled: false, thresholdDb: -45 },
    compressor: { enabled: true, thresholdDb: -50, ratio: 2, gainDb: 24 },
  };

  expect(peakAfter(settings, tone(0, 0.5), 0.5)).toBeLessThanOrEqual(1);
});

test('the framer says the level before and after shaping, and whether the gate is open', () => {
  const seen: { level: number; input: number; gateOpen: boolean }[] = [];
  const push = createTalkFramer(TALK_RATE, (_frame, level, info) => seen.push({ level, ...info }), {
    ...VOICE_OFF,
    boostDb: 12,
    gate: { enabled: true, thresholdDb: -45 },
  });
  push(Float32Array.from(tone(-30, 0.5)));

  const last = seen.at(-1);
  expect(last?.gateOpen).toBe(true);
  expect(gainToDb(last?.level ?? 0) - gainToDb(last?.input ?? 1)).toBeCloseTo(12, 0);
});

test('new settings take effect on the next sample', () => {
  const shaper = createVoiceShaper(TALK_RATE, VOICE_OFF);
  shaper.setSettings({ ...VOICE_OFF, boostDb: 20 });

  expect(shaper.process(0.01)).toBeCloseTo(0.1, 5);
});
