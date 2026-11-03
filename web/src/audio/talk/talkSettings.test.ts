import { afterEach, expect, test } from 'vitest';
import {
  TALK_DEFAULTS,
  readTalkSettings,
  resetTalkSettingsForTests,
  saveTalkSettings,
  talkSettings,
} from './talkSettings';

afterEach(() => {
  window.localStorage.clear();
  resetTalkSettingsForTests();
});

test('with nothing stored, a talk uses the defaults: the browser processing on and automatic loudness', () => {
  expect(talkSettings()).toEqual(TALK_DEFAULTS);
  expect(TALK_DEFAULTS.noiseSuppression && TALK_DEFAULTS.autoGainControl).toBe(true);
  expect(TALK_DEFAULTS.voice.mode).toBe('auto');
});

test('settings stored before loudness had a mode read as automatic; a manual choice is kept', () => {
  // The voice settings as stored before loudness had a mode.
  const older = Object.fromEntries(
    Object.entries(TALK_DEFAULTS.voice).filter(([key]) => key !== 'mode'),
  );

  expect(readTalkSettings({ ...TALK_DEFAULTS, voice: older }).voice.mode).toBe('auto');
  expect(
    readTalkSettings({ ...TALK_DEFAULTS, voice: { ...older, mode: 'manual' } }).voice.mode,
  ).toBe('manual');
  expect(readTalkSettings({ ...TALK_DEFAULTS, voice: { ...older, mode: 'loud' } }).voice.mode).toBe(
    'auto',
  );
});

test('what is saved is kept in this browser and read back after a reload', () => {
  const chosen = {
    ...TALK_DEFAULTS,
    microphoneId: 'usb-mic',
    noiseSuppression: false,
    voice: { ...TALK_DEFAULTS.voice, boostDb: 9 },
  };
  saveTalkSettings(chosen);
  resetTalkSettingsForTests();

  expect(talkSettings()).toEqual(chosen);
});

test('a stored value out of range or of the wrong kind is brought back to something usable', () => {
  const read = readTalkSettings({
    microphoneId: 42,
    noiseSuppression: 'yes',
    voice: {
      boostDb: 99,
      gate: { enabled: true, thresholdDb: -500 },
      compressor: { ratio: Number.NaN },
    },
  });

  expect(read.microphoneId).toBeNull();
  expect(read.noiseSuppression).toBe(true);
  expect(read.voice.boostDb).toBe(24);
  expect(read.voice.gate).toEqual({ enabled: true, thresholdDb: -80 });
  expect(read.voice.compressor.ratio).toBe(TALK_DEFAULTS.voice.compressor.ratio);
});

test('a broken entry is the defaults, not an error', () => {
  window.localStorage.setItem('bullseye.talk.v1', '{not json');

  expect(talkSettings()).toEqual(TALK_DEFAULTS);
});

test('AI noise removal is off unless this browser turned it on', () => {
  expect(TALK_DEFAULTS.aiNoiseRemoval).toBe(false);
  expect(readTalkSettings({ aiNoiseRemoval: true }).aiNoiseRemoval).toBe(true);
  expect(readTalkSettings({ aiNoiseRemoval: 'yes' }).aiNoiseRemoval).toBe(false);
});

test('AI noise removal’s strength is kept in range, its top being no limit', async () => {
  const { TALK_LIMITS, noiseLimit } = await import('./talkSettings');
  expect(TALK_DEFAULTS.aiNoiseLimitDb).toBe(TALK_LIMITS.aiNoiseLimitDb.max);
  expect(noiseLimit(TALK_DEFAULTS)).toBeNull();
  expect(readTalkSettings({ aiNoiseLimitDb: 2 }).aiNoiseLimitDb).toBe(6);
  expect(readTalkSettings({ aiNoiseLimitDb: 99 }).aiNoiseLimitDb).toBe(30);
  expect(noiseLimit(readTalkSettings({ aiNoiseLimitDb: 15 }))).toBe(15);
});
